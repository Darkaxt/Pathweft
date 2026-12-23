using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace FileExplorer;

internal sealed record GpuReading(string Id,string Name,double? Usage,long? Memory,long Capacity)
{public override string ToString()=>Name;}
internal sealed record DiskReading(string Id,double? Read,double? Write,double? Busy,double? LatencyMs=null);
internal sealed record RamReading(long Used,long Total)
{
    internal double Usage=>100d*Used/Total;
    // MONITOR-23: system handle total and kernel pools; absent in older saved samples (unknown, not zero).
    public long? KernelPaged {get;init;}
    public long? KernelNonpaged {get;init;}
    public long? Handles {get;init;}
}
internal sealed record PerformanceSample(DateTimeOffset Time,double? Cpu,GpuReading[] Gpus,DiskReading[] Disks,string Issue,RamReading Ram=null)
{
    // MONITOR-33: what used the CPU in the same second as Cpu. Absent in samples saved before 1.1.207.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]public CpuShare[] CpuApps {get;init;}
    // Sum over every process, and deferred-procedure plus interrupt time (drivers), as percent of the whole PC.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]public double? CpuProcesses {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]public double? CpuDrivers {get;init;}
    // PC-23: true when >1 processor group exists but only the primary group could be read.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]public bool CpuSingleGroupOnly {get;init;}
}
// Short JSON names: every saved sample carries up to five of these.
internal sealed record CpuShare([property:System.Text.Json.Serialization.JsonPropertyName("n")]string Name,[property:System.Text.Json.Serialization.JsonPropertyName("p")]int Pid,[property:System.Text.Json.Serialization.JsonPropertyName("u")]double Usage);
internal sealed record PerformanceProcessSnapshot(DateTimeOffset Time,ProcessMetric[] Apps,ProcessMetric[] GpuApps);

// One process-wide sampler. The recent hour includes automatic app snapshots;
// automatic bounded disk persistence extends that history. File ETW remains separately
// scoped and is never persisted. A time gap remains a displayed history gap.
internal sealed class PerformanceMonitor : IDisposable
{
    internal const int Capacity=3600;
    internal const int ProcessCapacity=360;
    internal static readonly TimeSpan ProcessCadence=TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan Cadence=TimeSpan.FromSeconds(1);
    static PerformanceMonitor current;
    internal static PerformanceMonitor Current=>current??=new();
    internal static void Stop(){current?.Dispose();current=null;}
    readonly object gate=new();
    readonly Queue<PerformanceSample> history=new(Capacity);
    readonly Queue<PerformanceProcessSnapshot> processHistory=new(ProcessCapacity);
    readonly CancellationTokenSource stopped=new();
    readonly Task sampling;
    internal event Action Changed;
    int detailKind;
    internal int DetailKind {get=>Volatile.Read(ref detailKind);set=>Volatile.Write(ref detailKind,value);}
    internal ProcessMetric[] Details {get;private set;}=Array.Empty<ProcessMetric>();
    readonly ProcessMetrics processMetrics=new();
    readonly PerformanceHistory persisted=new();
    readonly System.Collections.Concurrent.ConcurrentQueue<(PerformanceFact[] Facts,TaskCompletionSource Saved)> pendingChanges=new();
    internal Task SaveChanges(PerformanceFact[] facts)
    {
        if(facts.Length==0)return Task.CompletedTask;
        var saved=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);pendingChanges.Enqueue((facts,saved));return saved.Task;
    }
    internal string HistoryIssue=>persisted.Issue;
    internal PerformanceMonitor(){sampling=Task.Run(Run);}
    internal PerformanceSample Latest {get{lock(gate)return history.LastOrDefault();}}
    internal PerformanceSample[] History(){lock(gate)return history.ToArray();}
    internal PerformanceProcessSnapshot[] ProcessHistory(){lock(gate)return processHistory.ToArray();}
    internal void RecordProcesses(DateTimeOffset time,ProcessMetric[] apps,ProcessMetric[] gpus)
    {
        var selected=PerformanceHistory.SelectApps(apps,gpus);
        var identities=selected.Select(x=>(x.Pid,x.Started)).ToHashSet();
        var snapshot=new PerformanceProcessSnapshot(time,selected,(gpus??[]).Where(x=>x.Adapter!=null&&identities.Contains((x.Pid,x.Started))).ToArray());
        lock(gate)
        {
            while(processHistory.Count>0&&(processHistory.Count>=ProcessCapacity||time-processHistory.Peek().Time>=TimeSpan.FromHours(1)))processHistory.Dequeue();
            processHistory.Enqueue(snapshot);
        }
    }
    internal void Record(PerformanceSample sample)
    {
        lock(gate)
        {
            while(history.Count>0&&(history.Count>=Capacity||sample.Time-history.Peek().Time>=TimeSpan.FromHours(1)))history.Dequeue();
            history.Enqueue(sample);
        }
        Changed?.Invoke();
    }
    async Task Run()
    {
        using var source=new WindowsPerformanceCounters();
        using var clock=new PeriodicTimer(Cadence);
        DateTimeOffset lastApps=default;
        while(!stopped.IsCancellationRequested)
        {
            // One failed native or history read skips this sample; it must not end
            // collection for the rest of the session or rethrow at shutdown.
            try
            {
                var sample=source.Read();
                // The UI may switch cards during a native read. One selection
                // owns this entire tick, including the array that is published.
                int kind=DetailKind;
                bool recordApps=sample.Time-lastApps>=ProcessCadence;
                var apps=kind is 1 or 3||recordApps?processMetrics.Read():null;
                var gpuApps=kind==2||recordApps?source.GpuProcesses():null;
                Details=kind is 1 or 3?apps:kind==2?gpuApps:Array.Empty<ProcessMetric>();
                if(recordApps)RecordProcesses(sample.Time,apps,gpuApps);
                var changes=pendingChanges.ToArray();
                if(persisted.Record(sample,recordApps?apps:null,recordApps?gpuApps:null,changes.SelectMany(x=>x.Facts).ToArray()))
                    foreach(var change in changes){pendingChanges.TryDequeue(out _);change.Saved.TrySetResult();}
                else if(persisted.Issue!=null)foreach(var change in changes){pendingChanges.TryDequeue(out _);change.Saved.TrySetException(new System.IO.IOException(persisted.Issue));}
                if(recordApps)lastApps=sample.Time;
                Record(sample);
            }
            catch(Exception error)when(error is System.ComponentModel.Win32Exception or System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException){}
            try{if(!await clock.WaitForNextTickAsync(stopped.Token))break;}
            catch(OperationCanceledException)when(stopped.IsCancellationRequested){break;}
        }
    }
    public void Dispose(){stopped.Cancel();sampling.GetAwaiter().GetResult();while(pendingChanges.TryDequeue(out var pending))pending.Saved.TrySetException(new OperationCanceledException("Collector stopped before saving changes"));persisted.Dispose();stopped.Dispose();}
}

internal sealed class WindowsPerformanceCounters : IDisposable
{
    readonly IntPtr query;
    readonly IntPtr engines,memory,reads,writes,idle,latency;
    Dictionary<string,double> lastEngines=new();
    readonly GpuAdapterCache adapterCache=new();
    DateTimeOffset lastAdapterCheck=DateTimeOffset.UtcNow;
    static readonly TimeSpan AdapterCheckCadence=TimeSpan.FromSeconds(10);
    readonly CpuGroupSampler cpuGroups=new();
    DateTimeOffset previousTime;
    static readonly Regex gpuId=new(@"luid_(0x[0-9a-f]+)_(0x[0-9a-f]+)_phys_(\d+)",RegexOptions.Compiled|RegexOptions.IgnoreCase);
    internal WindowsPerformanceCounters()
    {
        if(PdhOpenQuery(null,UIntPtr.Zero,out query)!=0)return;
        engines=Add(@"\GPU Engine(*)\Utilization Percentage");
        memory=Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        reads=Add(@"\PhysicalDisk(*)\Disk Read Bytes/sec");
        writes=Add(@"\PhysicalDisk(*)\Disk Write Bytes/sec");
        idle=Add(@"\PhysicalDisk(*)\% Idle Time");
        // SysOptimizer ResourceMonitor: Avg. Disk sec/Transfer is seconds,
        // unlike the millisecond label used by its disk detail chart.
        latency=Add(@"\PhysicalDisk(*)\Avg. Disk sec/Transfer");
    }
    IntPtr Add(string path)=>PdhAddEnglishCounter(query,path,UIntPtr.Zero,out var counter)==0?counter:IntPtr.Zero;
    internal PerformanceSample Read()
    {
        var now=DateTimeOffset.UtcNow;
        bool continuous=previousTime!=default&&now-previousTime<TimeSpan.FromSeconds(5);
        // PC-23: aggregate processor times across all active processor groups.
        var cpuReading=cpuGroups.Read(continuous);
        double? cpu=cpuReading.Cpu;ulong window=cpuReading.Window;
        // MONITOR-33: the processes' share of this same window, read right after the total.
        var (cpuApps,cpuProcesses)=cpuTracker.Read(window);
        previousTime=now;
        // PC-24: check IDXGIFactory1.IsCurrent() periodically; re-enumerate only when topology changed.
        if(now-lastAdapterCheck>=AdapterCheckCadence)
        {
            adapterCache.RefreshIfChanged();
            lastAdapterCheck=now;
        }
        uint status=query==IntPtr.Zero?0xC0000BBD:PdhCollectQueryData(query);
        var gpuValues=lastEngines=Values(engines);var mem=Values(memory);
        var gpus=GpuInventory.BuildReadings(adapterCache.Current,gpuValues,mem,continuous);
        var r=Values(reads);var w=Values(writes);var quiet=Values(idle);var delays=Values(latency);
        var disks=r.Keys.Concat(w.Keys).Distinct().Where(x=>x!="_Total").Select(id=>new DiskReading(id,
            continuous&&r.TryGetValue(id,out var rv)?rv:null,continuous&&w.TryGetValue(id,out var wv)?wv:null,
            continuous&&quiet.TryGetValue(id,out var qv)?Math.Clamp(100-qv,0,100):null,
            continuous&&delays.TryGetValue(id,out var seconds)?seconds*1000:null)).ToArray();
        var physical=new MemoryStatus{Length=(uint)Marshal.SizeOf<MemoryStatus>()};
        RamReading ram=GlobalMemoryStatusEx(ref physical)&&physical.Total>0&&physical.Available<=physical.Total?
            new((long)(physical.Total-physical.Available),(long)physical.Total):null;
        var kernel=new PerformanceInformation{Size=(uint)Marshal.SizeOf<PerformanceInformation>()};
        if(ram!=null&&GetPerformanceInfo(ref kernel,kernel.Size))
        {
            long page=(long)kernel.PageSize.ToUInt64();
            ram=ram with{KernelPaged=(long)kernel.KernelPaged.ToUInt64()*page,KernelNonpaged=(long)kernel.KernelNonpaged.ToUInt64()*page,Handles=kernel.HandleCount};
        }
        var sample=new PerformanceSample(now,cpu,gpus,disks,status==0?null:$"Windows counters unavailable (0x{status:X8})",ram){CpuSingleGroupOnly=cpuReading.SingleGroupOnly};
        return cpu==null||cpuApps==null?sample:sample with{CpuApps=cpuApps,CpuProcesses=Math.Round(Math.Min(cpuProcesses,cpu.Value),1),CpuDrivers=cpuReading.Drivers is {} d?Math.Round(d,1):null};
    }
    internal static string Id(string instance){var match=gpuId.Match(instance);return match.Success?match.Value.ToLowerInvariant():null;}
    internal ProcessMetric[] GpuProcesses()
    {
        // MONITOR-23: one Toolhelp snapshot per read, taken only when a GPU process exists.
        var parents=new Lazy<Dictionary<int,int>>(ProcessParents.Read);
        return lastEngines.Where(x=>x.Key.StartsWith("pid_",StringComparison.Ordinal))
        .GroupBy(x=>(Pid:x.Key.Split('_')[1],Adapter:Id(x.Key))).Select(group=>
        {
            int.TryParse(group.Key.Pid,out int pid);string name="Unavailable";long started=0;
            try{using var process=Process.GetProcessById(pid);name=process.ProcessName;started=process.StartTime.ToUniversalTime().Ticks;}
            catch(Exception ex)when(ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){}
            return new ProcessMetric(pid,started,name,Math.Clamp(group.GroupBy(x=>Id(x.Key)+x.Key[(x.Key.IndexOf("_eng_",StringComparison.Ordinal)+5)..]).Max(g=>g.Sum(x=>x.Value)),0,100),0,group.Key.Adapter)
                {ParentEnded=started==0?null:ProcessParents.Ended(pid,started,parents.Value,ProcessParents.StartOf)};
        }).OrderByDescending(x=>x.Usage).ToArray();
    }
    internal Dictionary<string,double> Values(IntPtr counter)
    {
        var result=new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
        if(counter==IntPtr.Zero)return result;
        uint bytes=0,count=0;uint status=PdhGetFormattedCounterArray(counter,0x200|0x8000,ref bytes,ref count,IntPtr.Zero);
        if(status!=0x800007D2||bytes==0||bytes>8*1024*1024)return result;
        var buffer=Marshal.AllocHGlobal((int)bytes);
        try
        {
            if(PdhGetFormattedCounterArray(counter,0x200|0x8000,ref bytes,ref count,buffer)!=0)return result;
            int stride=Marshal.SizeOf<CounterItem>();
            for(int n=0;n<count;n++)
            {
                var item=Marshal.PtrToStructure<CounterItem>(buffer+n*stride);
                if(item.Value.Status<=1&&double.IsFinite(item.Value.Number))result[Marshal.PtrToStringUni(item.Name)]=Math.Max(0,item.Value.Number);
            }
        }
        finally{Marshal.FreeHGlobal(buffer);}
        return result;
    }
    internal static DiskReading ForPath(PerformanceSample sample,string path)
    {
        return ForDisk(sample,PhysicalDisk(path));
    }
    internal static DiskReading ForDisk(PerformanceSample sample,uint? number)=>number is {} disk?
        sample?.Disks.FirstOrDefault(d=>uint.TryParse(d.Id.Split(' ')[0],out uint id)&&id==disk):null;
    internal static uint? PhysicalDisk(string path)=>MapPath(path).Disk;
    internal static (string Folder,string Volume,uint? Disk) MapPath(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||!System.IO.Path.IsPathFullyQualified(path)||path.StartsWith(@"\\"))return default;
        string root=System.IO.Path.GetPathRoot(path);
        if(CloudVolumes.GoogleRoots().Contains(root)||GetDriveType(root) is not (2 or 3))return default;
        using var directory=CreateFile(path,0,7,IntPtr.Zero,3,0x02000000,IntPtr.Zero);
        var final=new StringBuilder(32768);
        if(directory.IsInvalid||GetFinalPathNameByHandle(directory,final,(uint)final.Capacity,0) is not (>0 and <32768))return default;
        string canonical=final.ToString();if(canonical.StartsWith(@"\\?\"))canonical=canonical[4..];
        if(canonical.StartsWith("UNC\\",StringComparison.OrdinalIgnoreCase))return default;
        var mount=new StringBuilder(32768);var name=new StringBuilder(128);
        if(!GetVolumePathName(canonical,mount,(uint)mount.Capacity)||GetDriveType(mount.ToString()) is not (2 or 3))return default;
        var location=(Folder:canonical,Volume:mount.ToString(),Disk:(uint?)null);
        if(!GetVolumeNameForVolumeMountPoint(mount.ToString(),name,(uint)name.Capacity))return location;
        using var volume=CreateFile(name.ToString().TrimEnd('\\'),0,7,IntPtr.Zero,3,0,IntPtr.Zero);
        if(volume.IsInvalid)return location;
        // A single extent is unambiguous. Spanned/virtual volumes are explicitly
        // unavailable rather than borrowing one backing device's throughput.
        var extent=new byte[32];
        if(DeviceIoControl(volume,0x00560000,IntPtr.Zero,0,extent,(uint)extent.Length,out uint bytes,IntPtr.Zero)&&bytes>=32&&
            BitConverter.ToUInt32(extent,0)==1)location.Disk=BitConverter.ToUInt32(extent,8);
        return location;
    }
    [StructLayout(LayoutKind.Explicit,Size=16)]struct CounterValue{[FieldOffset(0)]public uint Status;[FieldOffset(8)]public double Number;}
    [StructLayout(LayoutKind.Sequential)]struct CounterItem{public IntPtr Name;public CounterValue Value;}
    [StructLayout(LayoutKind.Sequential)]struct MemoryStatus
    {
        public uint Length,Load;
        public ulong Total,Available,TotalPageFile,AvailablePageFile,TotalVirtual,AvailableVirtual,AvailableExtended;
    }
    [StructLayout(LayoutKind.Sequential)]struct PerformanceInformation
    {
        public uint Size;
        public UIntPtr CommitTotal,CommitLimit,CommitPeak,PhysicalTotal,PhysicalAvailable,SystemCache,KernelTotal,KernelPaged,KernelNonpaged,PageSize;
        public uint HandleCount,ProcessCount,ThreadCount;
    }
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll",EntryPoint="K32GetPerformanceInfo",SetLastError=true)]static extern bool GetPerformanceInfo(ref PerformanceInformation information,uint size);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode,EntryPoint="PdhOpenQueryW")]static extern uint PdhOpenQuery(string source,UIntPtr data,out IntPtr query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode,EntryPoint="PdhAddEnglishCounterW")]static extern uint PdhAddEnglishCounter(IntPtr query,string path,UIntPtr data,out IntPtr counter);
    [DllImport("pdh.dll")]static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode,EntryPoint="PdhGetFormattedCounterArrayW")]static extern uint PdhGetFormattedCounterArray(IntPtr counter,uint format,ref uint size,ref uint count,IntPtr buffer);
    [DllImport("pdh.dll")]static extern uint PdhCloseQuery(IntPtr query);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetSystemTimes(out ulong idle,out ulong kernel,out ulong user);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,EntryPoint="GetDriveTypeW")]static extern uint GetDriveType(string root);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,EntryPoint="GetVolumePathNameW")]static extern bool GetVolumePathName(string path,StringBuilder mount,uint length);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,EntryPoint="GetFinalPathNameByHandleW")]static extern uint GetFinalPathNameByHandle(SafeFileHandle file,StringBuilder name,uint length,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,EntryPoint="GetVolumeNameForVolumeMountPointW")]static extern bool GetVolumeNameForVolumeMountPoint(string mount,StringBuilder name,uint length);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,EntryPoint="CreateFileW",SetLastError=true)]static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool DeviceIoControl(SafeFileHandle file,uint code,IntPtr input,uint inputLength,byte[] output,uint outputLength,out uint returned,IntPtr overlapped);
    readonly CpuTracker cpuTracker=new();
    public void Dispose(){if(query!=IntPtr.Zero)PdhCloseQuery(query);cpuTracker.Dispose();cpuGroups.Dispose();adapterCache.Dispose();}
}

// PC-23: group-aware CPU time aggregation across all active processor groups.
internal readonly record struct ProcessorGroupTimes(ulong Idle,ulong Kernel,ulong User,ulong Drivers);
internal readonly record struct CpuGroupReading(double? Cpu,ulong Window,double? Drivers,bool SingleGroupOnly);

internal sealed class CpuGroupSampler : IDisposable
{
    readonly Func<int> getGroupCount;
    readonly Func<ushort,ProcessorGroupTimes?> readGroup;
    readonly Func<(ulong Idle,ulong Kernel,ulong User)?> readPrimaryGroup;
    IntPtr buffer;int size;
    bool hasPrevious;ulong prevIdle,prevKernel,prevUser,prevDrivers;
    bool prevSingleGroup;

    internal CpuGroupSampler()
    {
        getGroupCount=()=>Math.Max(1,(int)GetActiveProcessorGroupCount());
        readGroup=ReadNativeGroup;
        readPrimaryGroup=()=>GetSystemTimes(out ulong i,out ulong k,out ulong u)?(i,k,u):null;
    }
    internal CpuGroupSampler(Func<int> getGroupCount,Func<ushort,ProcessorGroupTimes?> readGroup,Func<(ulong Idle,ulong Kernel,ulong User)?> readPrimaryGroup=null)
    {
        this.getGroupCount=getGroupCount;
        this.readGroup=readGroup;
        this.readPrimaryGroup=readPrimaryGroup;
    }

    internal CpuGroupReading Read(bool continuous)
    {
        int groups=Math.Max(1,getGroupCount());
        ulong idle=0,kernel=0,user=0,drivers=0;
        bool allOk=true;
        for(ushort g=0;g<groups;g++)
        {
            var part=readGroup(g);
            if(part is not {} p){allOk=false;break;}
            idle+=p.Idle;kernel+=p.Kernel;user+=p.User;drivers+=p.Drivers;
        }
        bool singleGroupOnly=false;
        bool hasDrivers=allOk;
        if(!allOk)
        {
            var fallback=readPrimaryGroup?.Invoke();
            if(fallback is not {} fb){hasPrevious=false;return new(null,0,null,groups>1);}
            idle=fb.Idle;kernel=fb.Kernel;user=fb.User;drivers=0;
            singleGroupOnly=groups>1;
        }
        double? cpu=null;ulong window=0;double? driverShare=null;
        if(continuous&&hasPrevious&&prevSingleGroup==singleGroupOnly&&kernel>=prevKernel&&user>=prevUser&&idle>=prevIdle)
        {
            ulong total=(kernel-prevKernel)+(user-prevUser);
            if(total>0)
            {
                cpu=Math.Clamp(100d*(1-(double)(idle-prevIdle)/total),0,100);
                // PC-23: only expose the window for per-process shares when it covers all groups.
                if(!singleGroupOnly)
                {
                    window=total;
                    if(hasDrivers&&drivers>=prevDrivers)driverShare=Math.Min(100,100d*(drivers-prevDrivers)/total);
                }
            }
        }
        hasPrevious=true;prevIdle=idle;prevKernel=kernel;prevUser=user;prevDrivers=drivers;prevSingleGroup=singleGroupOnly;
        return new(cpu,window,driverShare,singleGroupOnly);
    }

    ProcessorGroupTimes? ReadNativeGroup(ushort group)
    {
        while(true)
        {
            if(size==0)size=Math.Max(48*64,48);
            if(buffer==IntPtr.Zero)buffer=Marshal.AllocHGlobal(size);
            ushort g=group;
            int status=NtQuerySystemInformationEx(8,ref g,sizeof(ushort),buffer,size,out int needed);
            if(status==0)
            {
                ulong idle=0,kernel=0,user=0,drivers=0;
                for(int n=0;n+48<=needed;n+=48)
                {
                    idle+=(ulong)Marshal.ReadInt64(buffer,n);
                    kernel+=(ulong)Marshal.ReadInt64(buffer,n+8);
                    user+=(ulong)Marshal.ReadInt64(buffer,n+16);
                    drivers+=(ulong)Marshal.ReadInt64(buffer,n+24)+(ulong)Marshal.ReadInt64(buffer,n+32);
                }
                return new(idle,kernel,user,drivers);
            }
            if(status!=unchecked((int)0xC0000004)||size>=4<<20)return null;
            Marshal.FreeHGlobal(buffer);buffer=IntPtr.Zero;size=Math.Max(size*2,needed+48*8);
        }
    }

    public void Dispose(){if(buffer!=IntPtr.Zero){Marshal.FreeHGlobal(buffer);buffer=IntPtr.Zero;}}
    [DllImport("kernel32.dll")]static extern ushort GetActiveProcessorGroupCount();
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetSystemTimes(out ulong idle,out ulong kernel,out ulong user);
    [DllImport("ntdll.dll")]static extern int NtQuerySystemInformationEx(int kind,ref ushort input,int inputLength,IntPtr buffer,int length,out int needed);
}

// PC-24: build GPU readings from counter instances whose adapter is in the current DXGI
// inventory (preserving counter order) so removed adapters' lingering counters retire.
internal static class GpuInventory
{
    internal static GpuReading[] BuildReadings(
        IReadOnlyDictionary<string,(string Name,long Capacity)> adapters,
        IReadOnlyDictionary<string,double> gpuValues,
        IReadOnlyDictionary<string,double> mem,
        bool continuous)
    {
        var names=gpuValues.Keys.Concat(mem.Keys).Select(WindowsPerformanceCounters.Id)
            .Where(x=>x!=null&&(adapters.Count==0||adapters.ContainsKey(x))).Distinct().ToArray();
        return names.Select(id=>
        {
            var busy=gpuValues.Where(x=>WindowsPerformanceCounters.Id(x.Key)==id)
                .GroupBy(x=>x.Key[(x.Key.IndexOf("_eng_",StringComparison.Ordinal)+5)..])
                .Select(group=>group.Sum(x=>x.Value)).ToArray();
            (string Name,long Capacity) identity=adapters.TryGetValue(id,out var info)?info:("GPU adapter unavailable",0L);
            return new GpuReading(id,identity.Name,continuous&&busy.Length>0?Math.Clamp(busy.Max(),0,100):null,
                mem.Where(x=>WindowsPerformanceCounters.Id(x.Key)==id).Select(x=>(long?)x.Value).FirstOrDefault(),identity.Capacity);
        }).ToArray();
    }
}

// PC-24: keeps one IDXGIFactory1 and checks IsCurrent() before re-enumerating adapters,
// avoiding unnecessary DXGI enumeration that could wake a sleeping laptop GPU.
internal sealed class GpuAdapterCache : IDisposable
{
    IntPtr factory;
    Dictionary<string,(string Name,long Capacity)> current;
    internal IReadOnlyDictionary<string,(string Name,long Capacity)> Current=>current;
    internal GpuAdapterCache(){current=GpuAdapters.Read(out factory);}
    internal void RefreshIfChanged()
    {
        if(factory!=IntPtr.Zero&&GpuAdapters.IsCurrent(factory))return;
        if(factory!=IntPtr.Zero){Marshal.Release(factory);factory=IntPtr.Zero;}
        current=GpuAdapters.Read(out factory);
    }
    public void Dispose(){if(factory!=IntPtr.Zero){Marshal.Release(factory);factory=IntPtr.Zero;}}
}

// MONITOR-33: every process's CPU time over the same one-second window as the total, from one
// SystemProcessInformation read. It opens no process, so services and protected processes count too.
// A process that starts and ends inside one second is never seen here; its time stays in the remainder.
internal sealed class CpuTracker : IDisposable
{
    internal const int Kept=5;internal const double Least=1;
    IntPtr buffer;int size=1<<20;
    Dictionary<(int Pid,long Created),(long Time,string Name)> previous=new();
    // window: kernel+user time of all processors since the last read (100 ns units); 0 when there is no window.
    internal (CpuShare[] Top,double Processes) Read(ulong window)
    {
        int length=Query();
        if(length==0){previous.Clear();return (null,0);}
        var next=new Dictionary<(int,long),(long,string)>(previous.Count+16);var shares=new List<CpuShare>();double sum=0;
        for(int offset=0;;)
        {
            IntPtr entry=buffer+offset;
            int pid=(int)Marshal.ReadInt64(entry,80);
            if(pid!=0)
            {
                long created=Marshal.ReadInt64(entry,32),time=Marshal.ReadInt64(entry,40)+Marshal.ReadInt64(entry,48);
                bool known=previous.TryGetValue((pid,created),out var old);string name=known?old.Name:Image(entry);
                next[(pid,created)]=(time,name);
                if(window>0&&known&&time>=old.Time)
                {
                    double share=100d*(time-old.Time)/window;sum+=share;
                    if(share>=Least)shares.Add(new(name,pid,Math.Round(Math.Min(100,share),1)));
                }
            }
            int step=Marshal.ReadInt32(entry);if(step==0||offset+step>=length)break;offset+=step;
        }
        previous=next;
        return window==0?(null,0):(shares.OrderByDescending(x=>x.Usage).Take(Kept).ToArray(),Math.Min(100,sum));
    }
    int Query()
    {
        while(true)
        {
            if(buffer==IntPtr.Zero)buffer=Marshal.AllocHGlobal(size);
            int status=NtQuerySystemInformation(5,buffer,size,out int needed);
            if(status==0)return needed;
            if(status!=unchecked((int)0xC0000004)||size>=64<<20)return 0;
            Marshal.FreeHGlobal(buffer);buffer=IntPtr.Zero;size=Math.Max(size*2,needed+(256<<10));
        }
    }
    static string Image(IntPtr entry)
    {
        int bytes=(ushort)Marshal.ReadInt16(entry,56);IntPtr text=Marshal.ReadIntPtr(entry,64);
        if(bytes==0||text==IntPtr.Zero)return "System";
        string name=Marshal.PtrToStringUni(text,bytes/2);
        // The same naming as the app snapshots (Process.ProcessName): no .exe.
        return name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?name[..^4]:name;
    }
    [DllImport("ntdll.dll")]static extern int NtQuerySystemInformation(int kind,IntPtr buffer,int length,out int needed);
    public void Dispose()
    {
        if(buffer!=IntPtr.Zero){Marshal.FreeHGlobal(buffer);buffer=IntPtr.Zero;}
    }
}

internal sealed record ProcessMetric(int Pid,long Started,string Process,double Usage,long Memory,string Adapter=null)
{
    public string Percent=>$"{Usage:0.0}%";public string MemoryText=>MainWindow.Fmt(Memory);
    // MONITOR-23: null is unknown (older history, GPU-only rows or an unreadable parent), never zero/false.
    public int? Handles {get;init;}
    public bool? ParentEnded {get;init;}
    public string ProcessLabel=>ParentEnded==true?Process+" · parent ended":Process;
    public string ParentMark=>ParentEnded==true?"parent ended":"";
    public System.Windows.Visibility ParentMarkVisibility=>ParentEnded==true?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
}
internal sealed class ProcessMetrics
{
    Dictionary<(int,long),TimeSpan> previous=new();long timestamp;
    internal ProcessMetric[] Read()
    {
        long now=Stopwatch.GetTimestamp();double seconds=timestamp==0?0:Stopwatch.GetElapsedTime(timestamp,now).TotalSeconds;timestamp=now;
        var next=new Dictionary<(int,long),TimeSpan>();var result=new List<ProcessMetric>();var starts=new Dictionary<int,long>();
        foreach(var process in Process.GetProcesses())
        {
            using(process)try
            {
                var key=(process.Id,process.StartTime.ToUniversalTime().Ticks);var total=process.TotalProcessorTime;next[key]=total;starts[key.Id]=key.Ticks;
                if(seconds>0&&previous.TryGetValue(key,out var old))result.Add(new(key.Id,key.Ticks,process.ProcessName,
                    Math.Clamp((total-old).TotalSeconds/seconds/Environment.ProcessorCount*100,0,100),process.WorkingSet64){Handles=process.HandleCount});
            }
            catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){}
        }
        previous=next;
        // Same enumeration plus one Toolhelp parent snapshot; no further collector.
        var parents=result.Count==0?null:ProcessParents.Read();
        return result.Select(x=>x with{ParentEnded=ProcessParents.Ended(x.Pid,x.Started,parents,pid=>starts.TryGetValue(pid,out long start)?(long?)start:null)}).OrderByDescending(x=>x.Usage).ToArray();
    }
}

internal static class GpuAdapters
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]struct Description
    {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Name;
        public uint Vendor,Device,SubSystem,Revision;
        public UIntPtr Video,System,Shared;
        public uint Low;public int High;public uint Flags;
    }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int Enumerate(IntPtr self,uint index,out IntPtr adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int Describe(IntPtr self,out Description description);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int IsCurrentFn(IntPtr self);
    [DllImport("dxgi.dll")]static extern int CreateDXGIFactory1(ref Guid id,out IntPtr factory);
    internal static bool IsCurrent(IntPtr factory)
    {
        if(factory==IntPtr.Zero)return false;
        // IDXGIFactory1::IsCurrent is vtable slot 13.
        var fn=Marshal.GetDelegateForFunctionPointer<IsCurrentFn>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory),13*IntPtr.Size));
        return fn(factory)!=0;
    }
    internal static Dictionary<string,(string Name,long Capacity)> Read()
    {
        var result=Read(out var factory);
        if(factory!=IntPtr.Zero)Marshal.Release(factory);
        return result;
    }
    internal static Dictionary<string,(string Name,long Capacity)> Read(out IntPtr factory)
    {
        var result=new Dictionary<string,(string,long)>();
        var iid=new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        if(CreateDXGIFactory1(ref iid,out factory)<0){factory=IntPtr.Zero;return result;}
        var enumerate=Marshal.GetDelegateForFunctionPointer<Enumerate>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory),12*IntPtr.Size));
        for(uint i=0;enumerate(factory,i,out var adapter)==0;i++)
        {
            try
            {
                var describe=Marshal.GetDelegateForFunctionPointer<Describe>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(adapter),10*IntPtr.Size));
                if(describe(adapter,out var desc)==0&&(desc.Flags&2)==0)
                    result[$"luid_0x{desc.High:x8}_0x{desc.Low:x8}_phys_0"]=(desc.Name,(long)desc.Video.ToUInt64());
            }
            finally{Marshal.Release(adapter);}
        }
        return result;
    }
}
