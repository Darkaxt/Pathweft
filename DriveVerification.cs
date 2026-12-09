#if DEBUG
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace FileExplorer;
public partial class MainWindow
{
    internal async Task VerifyDrive37(string root,Action<bool,string> check)
    {
        performance.AutomaticIo=false;Settings.Stats=2;ApplyStats();SetSinglePane(true);SetActive(Left);
        async Task Settle()=>await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);
        async Task Next()
        {
            var source=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Changed()=>source.TrySetResult();PerformanceMonitor.Current.Changed+=Changed;
            try{await source.Task;}finally{PerformanceMonitor.Current.Changed-=Changed;}await Settle();
        }
        await S1Verification.Navigate(Left,root);if(!PerformanceMode)await TogglePerformance();
        var mapped=await Task.Run(()=>WindowsPerformanceCounters.MapPath(root));
        check(mapped.Disk.HasValue,"Current folder resolves to a single physical disk extent");
        performance.SetFolder(root);performance.Select(PerformancePanel.Drive);await Next();await Next();
        await performance.DriveReadyForVerification;await Settle();
        var native=WindowsPerformanceCounters.ForDisk(PerformanceMonitor.Current.Latest,mapped.Disk);
        check(native is {Read:>=0,Write:>=0,Busy:>=0 and <=100,LatencyMs:>=0},"Real Windows physical-device read/write, idle and latency counters return correctly scaled observations");
        var health=performance.DriveHealthForVerification;
        check(health?.Disk==mapped.Disk&&health.Name.Length>0,"Native health identity belongs to the exact mapped physical drive");
        File.WriteAllText(Path.Combine(root,"drive-native.json"),JsonSerializer.Serialize(new{mapped,native,health},new JsonSerializerOptions{WriteIndented=true,IncludeFields=true}));
        // DRIVE-03 (#46 item 4): the health strip, from given readings (the real drive's values are whatever it reports).
        System.Windows.Media.Brush Key(string key)=>(System.Windows.Media.Brush)FindResource(key);
        performance.ShowDriveHealthForVerification(new(mapped.Disk.Value,"Verification NVMe SSD",DateTimeOffset.UtcNow,TempC:42,WarnTempC:80,LifePercent:98,PowerOnHours:4120,WrittenTB:28.4,WindowsHealth:"Healthy",CriticalWarning:0,Source:"NVMe health log"));await Settle();
        var strip=performance.DriveStripForVerification;
        check(strip.Pill=="Healthy"&&strip.Dot==Key("NetworkAllowed")&&Math.Abs(strip.Life-.98)<.001&&strip.LifeBar==Key("NetworkAllowed")&&Math.Abs(strip.Temp-42d/80)<.001&&strip.TempBar==Key("NetworkAllowed")
            &&strip.TempText=="42°C · warns at 80°C"&&strip.Tiles.SequenceEqual(["powered on: 4,120 h","written: 28.4 TB","Windows Storage: Healthy"]),
            "DRIVE-03: a healthy drive shows a green Healthy pill, a 98% life bar, a temperature bar against its 80°C warning and tiles for hours, writes and Windows status: "+strip.Pill+" "+strip.TempText+" "+string.Join(", ",strip.Tiles));
        await S1Verification.Snapshot(this,root,"drive-health-strip-healthy");
        performance.ShowDriveHealthForVerification(new(mapped.Disk.Value,"Verification NVMe SSD",DateTimeOffset.UtcNow,TempC:74,WarnTempC:80,LifePercent:8,PowerOnHours:41200,WrittenTB:612,WindowsHealth:"Warning",CriticalWarning:0));await Settle();
        strip=performance.DriveStripForVerification;
        check(strip.Pill=="Wear warning"&&strip.Dot==Key("TransferWarn")&&strip.LifeBar==Key("TransferWarn")&&strip.TempBar==Key("TransferWarn")&&strip.Tiles.Contains("Windows Storage: Warning"),
            "DRIVE-03: a worn drive near its temperature limit shows the warning colour on the pill and both bars: "+strip.Pill);
        await S1Verification.Snapshot(this,root,"drive-health-strip-warning");
        performance.ShowDriveHealthForVerification(new(mapped.Disk.Value,"Verification NVMe SSD",DateTimeOffset.UtcNow,TempC:83,WarnTempC:80,LifePercent:3,SpareBelowThreshold:true));await Settle();
        strip=performance.DriveStripForVerification;
        check(strip.Pill=="Back up this drive"&&strip.Dot==Key("TransferError")&&strip.LifeBar==Key("TransferError")&&strip.TempBar==Key("TransferError")&&strip.Temp==1&&strip.Tiles.Length==0,
            "DRIVE-03: a failing drive shows Back up this drive in red with red bars and no tiles for figures it lacks: "+strip.Pill);
        performance.ShowDriveHealthForVerification(new(mapped.Disk.Value,"Verification USB disk",DateTimeOffset.UtcNow,PermissionRequired:true));await Settle();
        strip=performance.DriveStripForVerification;
        check(strip.Pill=="Health unavailable"&&strip.Dot==Key("Muted")&&!strip.Meters&&strip.Tiles.Length==0&&performance.DriveFactsForVerification.Contains("require administrator access"),
            "DRIVE-03: a drive without figures shows Health unavailable in muted colour and says why: "+performance.DriveFactsForVerification);
        performance.ShowDriveHealthForVerification(null);await performance.DriveReadyForVerification;await Settle();
        check(WindowsPerformanceCounters.MapPath(@"\\server\share").Disk==null&&CloudVolumes.GoogleRoots().All(path=>WindowsPerformanceCounters.MapPath(path).Disk==null),"Remote and registered virtual drives never borrow cache-disk health or throughput");

        var smart=new byte[512];var identify=new byte[4096];
        BinaryPrimitives.WriteUInt16LittleEndian(smart.AsSpan(1),310);smart[3]=95;smart[4]=10;smart[5]=27;
        BinaryPrimitives.WriteUInt128LittleEndian(smart.AsSpan(48),1953125);BinaryPrimitives.WriteUInt128LittleEndian(smart.AsSpan(128),12345);
        BinaryPrimitives.WriteUInt16LittleEndian(identify.AsSpan(266),355);
        check(WindowsDriveHealth.Number(DBNull.Value)==null&&WindowsDriveHealth.Number(null)==null&&WindowsDriveHealth.Number((ushort)42)==42,"Unsupported WMI reliability properties remain absent for standard and elevated readers");
        var decoded=WindowsDriveHealth.FromNvme(new(7,"duplicate model",DateTimeOffset.UtcNow),smart,identify);
        check(decoded.Disk==7&&decoded.LifePercent==73&&decoded.PowerOnHours==12345&&Math.Abs(decoded.WrittenTB.Value-1)<.000001&&Math.Abs(decoded.TempC.Value-36.85)<.001&&Math.Abs(decoded.WarnTempC.Value-81.85)<.001,"NVMe units decode 128-bit lifetime writes, power-on hours, Celsius and percentage used without model-order attribution");
        check(new DriveHealth(0,"unknown",DateTimeOffset.UtcNow).Status.Text=="Health unavailable"&&decoded.Status.Text=="Healthy","Missing health never becomes Healthy; a valid zero critical-warning log can report it");
        check((decoded with{CriticalWarning=2}).Status.Text=="Running hot"&&(decoded with{SpareBelowThreshold=true}).Status.Level=="bad","Donor warning policy distinguishes temperature from failing spare/lifetime health");
        check(PerformanceHistory.DiskMatches("1 D:","1")&&!PerformanceHistory.DiskMatches("11 F:","1"),"Historical drive matching uses the complete physical number, not a model or substring");
        var old=JsonSerializer.Deserialize<DiskReading>("{\"Id\":\"1 D:\",\"Read\":20,\"Write\":30,\"Busy\":4}");
        check(old.LatencyMs==null,"Existing saved history remains readable without inventing missing latency");
        var now=DateTimeOffset.UtcNow;string db=Path.Combine(root,"drive-history.sqlite");
        var samples=Enumerable.Range(0,180).Select(i=>new PerformanceSample(now.AddSeconds(-900+i*5),20,[],
            [new(mapped.Disk+" D:",1000000+i*10000,500000+(i%20)*20000,i%100,i%9*.4),new("99 Z:",9e10,9e10,100,999)],null)).ToArray();
        using(var store=new PerformanceHistory(db))foreach(var sample in samples)store.Record(sample,[],[]);
        var query=new PerformanceQuery(Metric:"disk",Device:mapped.Disk.Value.ToString(),From:now.AddMinutes(-20),To:now);
        var result=PerformanceHistory.Query(query,source:db);
        check(result.DrivePoints.Length>0&&result.DrivePoints.Length<=1202&&result.DrivePoints.Any(p=>p.LatencyMs>0)&&result.DrivePoints.All(p=>p.Read<1e8),"Persisted drive-specific channels retain latency and peaks within the bounded historical bucket count");
        performance.SetHistorySourceForVerification(db);await performance.HistoryForVerification(0);await Settle();
        check(performance.TimelineForVerification.DriveCountForVerification>0,"Historical activity presents donor-style throughput and latency tracks inside the existing investigation");
        var timeline=performance.TimelineForVerification;
        timeline.SelectMomentForVerification(now.AddMinutes(-8));await performance.InvestigationReadyForVerification;await Settle();
        check(timeline.DriveCountForVerification>0,"Pinning a historical drive moment preserves both channel tracks without inventing per-process history");
        timeline.SelectRangeForVerification(now.AddMinutes(-10),now.AddMinutes(-5));await performance.InvestigationReadyForVerification;await Settle();
        check(timeline.DriveCountForVerification>0&&timeline.From>=now.AddMinutes(-10)&&timeline.To<=now.AddMinutes(-5),"Time selection drives both channel plots without losing drive history");
        performance.ResetInvestigationForVerification();await Settle();performance.SetHistorySourceForVerification(db);await performance.HistoryForVerification(0);await Settle();
        foreach(string theme in new[]{"dark","light"})foreach(double scale in new[]{1d,1.5})foreach(double width in new[]{1400d,820d})
        {
            Settings.NativeMode=theme;Settings.TextScale=scale;ApplyAppearance();Width=width;Height=850;await Settle();
            check(performance.RevealTimelineForVerification(),"Both drive tracks are reachable at "+theme+scale+width);
            await S1Verification.Snapshot(this,root,$"drive-{theme}-{scale*100:0}-{width:0}");
        }
        Settings.NativeMode="dark";Settings.TextScale=1;ApplyAppearance();Width=1400;performance.SetHistorySourceForVerification(null);performance.LiveForVerification();await Next();
        var failed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Failed(string message)=>failed.TrySetResult();Left.Error+=Failed;
        try{Left.Navigate(@"\\localhost\pathweft-missing-share");await failed.Task;}finally{Left.Error-=Failed;}
        performance.SetFolder(Left.Dir);await performance.DriveMappingForVerification;await Settle();
        check(performance.DriveFactsForVerification.Contains("Physical drive unavailable"),"Navigation clears drive identity and health for an unsupported path");
        await S1Verification.Navigate(Left,root);performance.SetFolder(root);await performance.DriveMappingForVerification;await performance.DriveReadyForVerification;await Settle();
        check(performance.DriveHealthForVerification?.Disk==mapped.Disk,"Returning to the local path restores its actual health identity");
        foreach(var volume in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed&&d.IsReady))
        {
            var other=await Task.Run(()=>WindowsPerformanceCounters.MapPath(volume.RootDirectory.FullName));
            if(!other.Disk.HasValue||other.Disk==mapped.Disk)continue;
            await S1Verification.Navigate(Left,volume.RootDirectory.FullName);performance.SetFolder(Left.Dir);
            await performance.DriveMappingForVerification;await Settle();await performance.DriveReadyForVerification;await Settle();
            check(performance.DriveHealthForVerification?.Disk==other.Disk,"Navigation to another real physical drive replaces the health identity");
            await S1Verification.Navigate(Left,root);performance.SetFolder(root);
            await performance.DriveMappingForVerification;await Settle();await performance.DriveReadyForVerification;await Settle();
            check(performance.DriveHealthForVerification?.Disk==mapped.Disk,"Returning from another physical drive cannot retain its stale health result");
            break;
        }
        using var self=Process.GetCurrentProcess();self.Refresh();long before=self.PrivateMemorySize64;var cpu=self.TotalProcessorTime;var clock=Stopwatch.StartNew();
        for(int i=0;i<30;i++)await Next();self.Refresh();
        double use=(self.TotalProcessorTime-cpu).TotalSeconds/clock.Elapsed.TotalSeconds/Environment.ProcessorCount*100;
        File.WriteAllText(Path.Combine(root,"drive-cost.json"),JsonSerializer.Serialize(new{seconds=clock.Elapsed.TotalSeconds,cpuPercent=use,privateBytes=self.PrivateMemorySize64,privateChange=self.PrivateMemorySize64-before}));
        check(use<=2&&self.PrivateMemorySize64-before<32L*1024*1024,"Expanded dual-track drive view remains within measured CPU and memory growth budgets");
        // MONITOR-31 (#46 item 6): the RAM summary bar and the pinned process's handle types panel.
        performance.Select(PerformancePanel.Ram);await Next();await Next();
        performance.RamForVerification=new((long)(18.4*(1L<<30)),32L<<30){KernelPaged=1200L<<20,KernelNonpaged=420L<<20,Handles=142_300};
        performance.RefreshRamSummaryForVerification();await Settle();
        var ramView=performance.RamSummaryForVerification;
        check(ramView.Headline.Contains("in use",StringComparison.Ordinal)&&ramView.Segments.Length==3&&ramView.Segments[0].Fill==Key("Accent")&&ramView.Segments[1].Fill==Key("TransferWarn")&&ramView.Segments[2].Fill==Key("Palette.0AFFFFFF")
            &&ramView.Segments[1].Weight==(1620L<<20)&&ramView.Segments[0].Weight==(long)(18.4*(1L<<30))-(1620L<<20)&&ramView.Segments[2].Weight==(32L<<30)-(long)(18.4*(1L<<30)),
            "MONITOR-31 RAM summary: programs in the accent colour, kernel pools in the warning colour and free memory as a bar in proportion: "+ramView.Headline);
        check(ramView.Legend.Length==4&&ramView.Legend[0].StartsWith("Programs and Windows: ",StringComparison.Ordinal)&&ramView.Legend[1].StartsWith("Kernel pools: ",StringComparison.Ordinal)&&ramView.Legend[1].Contains("non-paged",StringComparison.Ordinal)
            &&ramView.Legend[2].StartsWith("Free: ",StringComparison.Ordinal)&&ramView.Legend[3]=="System handles: "+142_300.ToString("N0"),
            "MONITOR-31 the legend names each part with its size and the system handle badge: "+string.Join(" | ",ramView.Legend));
        var own=performance.PinOwnProcessForVerification();await Settle();
        check(own!=null,"Pathweft's own process is in the live RAM table to pin");
        if(own!=null)
        {
            await performance.ReadHandleTypesForVerification();await Settle();
            var panel=performance.HandlePanelForVerification;
            check(panel.Shown&&panel.Title.Contains($"(PID {own.Pid})",StringComparison.Ordinal)&&panel.Rows.Length>=3&&panel.Rows.Length<=8&&panel.Rows.Any(x=>x.StartsWith("File: ",StringComparison.Ordinal))
                &&panel.Fills.All(x=>x==Key("Accent"))&&panel.TotalBrush==Key("Muted"),
                "MONITOR-31 Handle types for the pinned process shows a panel of up to eight types with accent bars and a plain total: "+panel.Total+" "+string.Join(", ",panel.Rows));
            (string,int)[] many=[("Event",180_000),("File",60_000),("Key",20_000),("Thread",12_000),("Section",9_000),("Semaphore",7_000),("Mutant",5_000),("Token",3_000),("ALPC Port",2_000),("Timer",1_200),("Desktop",500),("WindowStation",300)];
            performance.ShowHandleTypesForVerification(own.Process,new(own.Pid,own.Started,many,300_000,null));await Settle();
            panel=performance.HandlePanelForVerification;
            check(panel.Total==300_000.ToString("N0")+" handles"&&panel.TotalBrush==Key("RiskHigh")&&panel.Rows.Length==8&&panel.Fills[0]==Key("RiskHigh")&&panel.Fills.Skip(1).All(x=>x==Key("Accent"))&&panel.More=="More types (4)",
                "MONITOR-31 at 250,000 handles the total and the largest type turn red and four further types wait behind More types: "+panel.Total+" "+panel.More);
            await S1Verification.Snapshot(this,root,"ram-summary-handle-types");
            performance.ClickHandleMoreForVerification();await Settle();
            panel=performance.HandlePanelForVerification;
            check(panel.Rows.Length==12&&panel.More=="Fewer types"&&panel.Rows[11]=="WindowStation: 300","MONITOR-31 More types lists every type: "+panel.Rows.Length);
            performance.ShowHandleTypesForVerification(own.Process,new(own.Pid,own.Started,[("Event",100_000),("File",30_000)],130_000,null));await Settle();
            panel=performance.HandlePanelForVerification;
            check(panel.TotalBrush==Key("TransferWarn")&&panel.Fills[0]==Key("TransferWarn")&&panel.More==null,"MONITOR-31 past 125,000 handles the total and the largest type take the warning colour");
            performance.UnpinForVerification(own);await Settle();
            check(!performance.HandlePanelForVerification.Shown,"MONITOR-31 unpinning the process closes its handle types panel");
        }
        performance.RamForVerification=new(8L<<30,16L<<30);performance.RefreshRamSummaryForVerification();await Settle();
        ramView=performance.RamSummaryForVerification;
        check(ramView.Segments.Length==2&&ramView.Legend.Contains("Kernel pools unavailable")&&!ramView.Legend.Any(x=>x.StartsWith("System handles",StringComparison.Ordinal)),
            "MONITOR-31 without kernel pool or handle counters the bar has two parts and says the pools are unavailable: "+string.Join(" | ",ramView.Legend));
        performance.RamForVerification=null;
        performance.Select(-1);check(HiddenTrialPresentation.ForegroundViolations==0,"Drive diagnostics never take over the user's desktop");
    }
}
#endif
