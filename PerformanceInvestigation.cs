using System.IO;
using Microsoft.Data.Sqlite;

namespace FileExplorer;

internal sealed record PerformanceTimelineData(PerformanceResult Activity,PerformanceFact[] Events,long EventCount);
internal sealed record PerformanceMoment(DateTimeOffset Requested,DateTimeOffset? Observed,PerformanceFact[] Apps,string Status);
// MONITOR-34: one bar of a marker card. Value is percent of the PC, or bytes on the RAM graph; Muted rows are not single processes.
internal sealed record SpikeShare(string Name,int? Pid,double Value,string Note,bool Muted=false);
internal sealed record PerformanceSpikeDetail(DateTimeOffset Time,string Metric,double? Total,SpikeShare[] Shares,string Note,SpikeShare[] Ended,string EndedNote);

// Read-only investigation over the automatic recent hour and saved history.
internal static class PerformanceInvestigation
{
    internal static PerformanceTimelineData Read(PerformanceQuery query,CancellationToken cancel=default,string source=null,PerformanceSample[] live=null,PerformanceProcessSnapshot[] liveApps=null)
    {
        var activity=PerformanceHistory.Query(query with{Tool="get_usage_summary"},cancel,source,live,liveApps);
        var events=PerformanceHistory.Query(query with{Tool="get_events"},cancel,source,live,liveApps);
        var spikes=PerformanceHistory.Query(query with{Tool="find_spikes"},cancel,source,live,liveApps);
        // Markers sit at a spike's peak and name the apps recorded there (MONITOR-22).
        var spikeRows=spikes.Rows.Select((x,i)=>x with{Time=x.PeakAt==default?x.Time:x.PeakAt,Name="Usage spike",
            Details=i<20?Attribute(query,x,cancel,source,live,liveApps):x.Name+" · "+x.Details}).ToArray();
        var growth=query.Metric=="ram"?Growth(query.From??DateTimeOffset.UtcNow.AddMinutes(-query.LastMinutes),query.To??DateTimeOffset.UtcNow,InstalledMemory,cancel,source,liveApps):[];
        // Handle growth (part of the event query for MCP) belongs to the RAM graph only.
        var eventRows=query.Metric=="ram"?events.Rows:events.Rows.Where(x=>x.Name!="Handle growth").ToArray();
        var markers=eventRows.Concat(spikeRows).Concat(growth).OrderBy(x=>x.Time).Take(query.Limit).ToArray();
        return new(activity,markers,events.Total-(events.Rows.Length-eventRows.Length)+spikes.Total+growth.Length);
    }
    internal const long HandleLevel=250_000,HandleGain=100_000;
    // MONITOR-23: one PID/start identity at or above 250,000 handles, or gaining at least 100,000
    // within 5 minutes while its count is still rising. One event per identity in the range.
    internal static PerformanceFact[] HandleGrowth(DateTimeOffset from,DateTimeOffset to,CancellationToken cancel=default,string source=null,PerformanceProcessSnapshot[] liveApps=null)
    {
        var series=new Dictionary<(string Name,int Pid,long Start),List<(long T,long H)>>();
        long live=liveApps is {Length:>0}?liveApps[0].Time.ToUnixTimeMilliseconds():long.MaxValue;
        string path=source??PerformanceHistory.FilePath;
        if(File.Exists(path))
        {
            SqliteRuntime.Ensure();using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());db.Open();
            using var command=db.CreateCommand();command.CommandText="PRAGMA query_only=ON; PRAGMA temp_store=MEMORY;";command.ExecuteNonQuery();
            // History saved before MONITOR-23 has no handle counts: unknown, so no event.
            if(PerformanceHistory.HasHandleColumns(db))
            {
                command.Parameters.AddWithValue("$from",from.ToUnixTimeMilliseconds());command.Parameters.AddWithValue("$to",to.ToUnixTimeMilliseconds());
                command.Parameters.AddWithValue("$live",live);command.Parameters.AddWithValue("$level",HandleLevel);command.Parameters.AddWithValue("$gain",HandleGain);
                command.CommandText="SELECT a.name,a.pid,a.start,a.t,a.handles FROM apps a JOIN (SELECT name,pid,start FROM apps WHERE t BETWEEN $from AND $to AND t<$live AND handles IS NOT NULL GROUP BY name,pid,start HAVING MAX(handles)>=$level OR MAX(handles)-MIN(handles)>=$gain) c "+
                    "ON a.name=c.name AND a.pid=c.pid AND a.start=c.start WHERE a.t BETWEEN $from AND $to AND a.t<$live AND a.handles IS NOT NULL ORDER BY a.name,a.pid,a.start,a.t";
                using var reader=command.ExecuteReader();
                while(reader.Read())
                {
                    cancel.ThrowIfCancellationRequested();var key=(reader.GetString(0),reader.GetInt32(1),reader.GetInt64(2));
                    if(!series.TryGetValue(key,out var list))series[key]=list=[];list.Add((reader.GetInt64(3),reader.GetInt64(4)));
                }
            }
        }
        foreach(var snapshot in liveApps??[])
        {
            cancel.ThrowIfCancellationRequested();if(snapshot.Time<from||snapshot.Time>to)continue;
            foreach(var app in snapshot.Apps)
            {
                if(app.Handles is not {} held)continue;var key=(app.Process,app.Pid,app.Started);
                if(!series.TryGetValue(key,out var list))series[key]=list=[];list.Add((snapshot.Time.ToUnixTimeMilliseconds(),held));
            }
        }
        var found=new List<PerformanceFact>();
        foreach(var (key,list) in series)
        {
            cancel.ThrowIfCancellationRequested();
            if(list.Max(x=>x.H)<HandleLevel&&list.Max(x=>x.H)-list.Min(x=>x.H)<HandleGain)continue;
            list.Sort();(long T,long H) high=default;long? began=null,levelAt=null;long gain=0,gainSpan=0;int window=0;
            for(int j=0;j<list.Count;j++)
            {
                var (t,h)=list[j];if(h>high.H)high=(t,h);
                if(h>=HandleLevel&&levelAt==null){levelAt=t;began??=t;}
                while(list[window].T<t-5*60_000)window++;
                if(j==0||h<=list[j-1].H)continue;
                // Still growing: gain over the lowest count within the preceding five minutes.
                var low=list[j];for(int i=j-1;i>=window;i--)if(list[i].H<low.H)low=list[i];
                if(h-low.H>=HandleGain){began=Math.Min(began??low.T,low.T);if(h-low.H>gain){gain=h-low.H;gainSpan=t-low.T;}}
            }
            if(began==null)continue;
            found.Add(new(DateTimeOffset.FromUnixTimeMilliseconds(began.Value),"Handle growth",key.Pid,null,high.H,list.Count,
                $"{key.Name} · {high.H:N0} handles at peak"+(levelAt!=null?$" · reached {HandleLevel:N0}":"")+(gain>0?$" · +{gain:N0} within {gainSpan/60_000d:0.#} min while growing":"")+" · sampled; not proof of cause")
                {Started=key.Start,PeakAt=DateTimeOffset.FromUnixTimeMilliseconds(high.T),Handles=high.H});
        }
        return found.ToArray();
    }
    internal static long InstalledMemory=>GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
    // Names the app with the largest share at the peak and, for RAM, the one that grew most since the spike began.
    static string Attribute(PerformanceQuery query,PerformanceFact spike,CancellationToken cancel,string source,PerformanceSample[] live,PerformanceProcessSnapshot[] liveApps)
    {
        if(query.Metric=="disk"||spike.PeakAt==default)return spike.Name+" · "+spike.Details;
        string head=$"{spike.Name.Split(" · ")[0].TrimEnd(' ','%')} {spike.Peak:0.#}%";
        // MONITOR-33: a CPU spike names the processes measured over that same second.
        if(query.Metric=="cpu"&&SampleAt(spike.PeakAt,cancel,source,live) is {CpuApps:{} measured} exact)
            return measured.Length==0?head+" · no single process used 1% or more in that second":
                head+" · "+string.Join(", ",measured.Take(3).Select(x=>$"{x.Name} {x.Usage:0.#}%"))+(exact.CpuDrivers>=5?$" · drivers {exact.CpuDrivers:0.#}%":"")+" · measured in the same second";
        var peak=Moment(query,spike.PeakAt,cancel,source,liveApps).Apps;
        if(peak.Length==0)return head+" · no app snapshot near the peak";
        var top=peak[0];string text=head+" · largest "+top.Name+" "+(query.Metric=="ram"?MainWindow.Fmt((long)(top.Average??0)):$"{top.Average:0.#}%");
        if(query.Metric=="ram"&&spike.Time<spike.PeakAt)
        {
            var before=Moment(query,spike.Time,cancel,source,liveApps).Apps.ToDictionary(x=>(x.Name,x.Pid),x=>x.Average??0);
            var grower=peak.Select(x=>(x.Name,Gain:(x.Average??0)-before.GetValueOrDefault((x.Name,x.Pid),0))).MaxBy(x=>x.Gain);
            if(grower.Gain>=256L<<20)text+=$" · {grower.Name} +{MainWindow.Fmt((long)grower.Gain)} since {spike.Time.ToLocalTime():t}";
        }
        return text+" · sampled; not proof of cause";
    }
    // Sustained working-set growth of one process identity: at least 15% of installed memory (min 2 GB)
    // gained over at least 8 minutes at 0.25 GB/min or more. Working-set trims of up to a quarter of the
    // gain and stalls under 5 minutes stay inside one interval; plateaus before growth are excluded.
    internal static PerformanceFact[] Growth(DateTimeOffset from,DateTimeOffset to,long installed,CancellationToken cancel=default,string source=null,PerformanceProcessSnapshot[] liveApps=null)
    {
        const long Gb=1L<<30;long minGain=Math.Max(2*Gb,installed*15/100);
        var series=new Dictionary<(string Name,int Pid,long Start),List<(long T,long M)>>();
        long live=liveApps is {Length:>0}?liveApps[0].Time.ToUnixTimeMilliseconds():long.MaxValue;
        string path=source??PerformanceHistory.FilePath;
        if(File.Exists(path))
        {
            SqliteRuntime.Ensure();using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());db.Open();
            using var command=db.CreateCommand();command.CommandText="PRAGMA query_only=ON; PRAGMA temp_store=MEMORY;";command.ExecuteNonQuery();
            command.Parameters.AddWithValue("$from",from.ToUnixTimeMilliseconds());command.Parameters.AddWithValue("$to",to.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$live",live);command.Parameters.AddWithValue("$gain",minGain);
            command.CommandText="SELECT a.name,a.pid,a.start,a.t,a.memory FROM apps a JOIN (SELECT name,pid,start FROM apps WHERE t BETWEEN $from AND $to AND t<$live GROUP BY name,pid,start HAVING MAX(memory)-MIN(memory)>=$gain) c "+
                "ON a.name=c.name AND a.pid=c.pid AND a.start=c.start WHERE a.t BETWEEN $from AND $to AND a.t<$live AND a.memory IS NOT NULL ORDER BY a.name,a.pid,a.start,a.t";
            using var reader=command.ExecuteReader();
            while(reader.Read())
            {
                cancel.ThrowIfCancellationRequested();var key=(reader.GetString(0),reader.GetInt32(1),reader.GetInt64(2));
                if(!series.TryGetValue(key,out var list))series[key]=list=[];list.Add((reader.GetInt64(3),reader.GetInt64(4)));
            }
        }
        foreach(var snapshot in liveApps??[])
        {
            cancel.ThrowIfCancellationRequested();if(snapshot.Time<from||snapshot.Time>to)continue;
            foreach(var app in snapshot.Apps)
            {
                var key=(app.Process,app.Pid,app.Started);
                if(!series.TryGetValue(key,out var list))series[key]=list=[];list.Add((snapshot.Time.ToUnixTimeMilliseconds(),app.Memory));
            }
        }
        var found=new List<PerformanceFact>();
        foreach(var (key,list) in series)
        {
            if(list.Count<2||list.Max(x=>x.M)-list.Min(x=>x.M)<minGain)continue;
            list.Sort();(long T,long M) start=default,begin=default,high=default;long previous=0;int count=0;bool open=false;
            void Close()
            {
                if(!open)return;open=false;long span=high.T-begin.T,gain=high.M-begin.M;
                if(span<8*60_000||gain<minGain||gain/(span/60_000d)<Gb/4)return;
                double rate=gain/(span/60_000d);
                found.Add(new(DateTimeOffset.FromUnixTimeMilliseconds(begin.T),"Memory growth",key.Pid,null,null,count,
                    $"{key.Name} · growing steadily ~{MainWindow.Fmt((long)rate)}/min for {span/60_000d:0} min · {MainWindow.Fmt(begin.M)} → {MainWindow.Fmt(high.M)} working set"){Started=key.Start,PeakAt=DateTimeOffset.FromUnixTimeMilliseconds(high.T)});
            }
            foreach(var (t,m) in list)
            {
                if(open&&(t-previous>30_000||m<high.M-Math.Max(256L<<20,(high.M-begin.M)/4)||t-high.T>5*60_000))Close();
                if(!open||m<start.M&&high.M<=start.M+(256L<<20)){start=begin=high=(t,m);count=0;open=true;}
                if(m>high.M)high=(t,m);
                // Growth begins at the last sample still level with the run's low point.
                if(m<=start.M+(256L<<20)){begin=(t,m);count=0;}
                previous=t;count++;
            }
            Close();
        }
        return found.ToArray();
    }
    internal static PerformanceMoment Moment(PerformanceQuery query,DateTimeOffset time,CancellationToken cancel=default,string source=null,PerformanceProcessSnapshot[] liveApps=null)
    {
        PerformanceHistory.Validate(query);
        cancel.ThrowIfCancellationRequested();
        if(query.Metric=="disk")return new(time,null,[],"Per-process drive I/O is available in live drive details; it is not retained in the background.");
        PerformanceMoment recent=null;
        foreach(var snapshot in liveApps??[])
        {
            cancel.ThrowIfCancellationRequested();
            if(Math.Abs((snapshot.Time-time).TotalSeconds)>10)continue;
            var apps=(query.Metric=="gpu"?snapshot.GpuApps.Where(x=>query.Device==null||x.Adapter==query.Device):snapshot.Apps).ToArray();
            if(apps.Length==0||recent!=null&&Math.Abs((recent.Observed.Value-time).Ticks)<=Math.Abs((snapshot.Time-time).Ticks))continue;
            recent=new(time,snapshot.Time,apps.OrderByDescending(x=>query.Metric=="ram"?x.Memory:x.Usage).Select(x=>new PerformanceFact(snapshot.Time,x.Process,x.Pid,query.Metric=="ram"?x.Memory:x.Usage,null,1,$"Started {new DateTime(x.Started,DateTimeKind.Utc):O}"+(query.Metric=="gpu"?" · "+x.Adapter:" · "+MainWindow.Fmt(x.Memory)+" working set")+Marks(x.Handles,x.ParentEnded)){Started=x.Started,Handles=x.Handles,ParentEnded=x.ParentEnded}).ToArray(),$"Observed {snapshot.Time.ToLocalTime():G} · automatic recent snapshot; selected heavy apps, not proof of cause.");
        }
        string path=source??PerformanceHistory.FilePath;
        if(!File.Exists(path))return recent??new(time,null,[],"No process observations near this moment. Recent snapshots are collected automatically while Pathweft runs; missing intervals are not zero activity.");
        SqliteRuntime.Ensure();using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());db.Open();
        using var command=db.CreateCommand();command.CommandText="PRAGMA query_only=ON; PRAGMA temp_store=MEMORY;";command.ExecuteNonQuery();
        long at=time.ToUnixTimeMilliseconds();
        command.Parameters.AddWithValue("$from",at-10000);command.Parameters.AddWithValue("$to",at+10000);command.Parameters.AddWithValue("$at",at);
        command.Parameters.AddWithValue("$live",liveApps is {Length:>0}?liveApps[0].Time.ToUnixTimeMilliseconds():long.MaxValue);
        string table=query.Metric=="gpu"?"gpu_apps":"apps";
        command.Parameters.AddWithValue("$device",query.Device??"");
        string device=query.Metric=="gpu"?" AND ($device='' OR adapter=$device)":"";
        command.CommandText=$"SELECT t FROM {table} WHERE t BETWEEN $from AND $to AND t<$live{device} ORDER BY abs(t-$at),t LIMIT 1";
        cancel.ThrowIfCancellationRequested();var nearest=command.ExecuteScalar();
        if(nearest==null)return recent??new(time,null,[],"No process snapshot within 10 seconds of this moment. Missing observations are not zero activity.");
        var observed=DateTimeOffset.FromUnixTimeMilliseconds(Convert.ToInt64(nearest));
        if(recent!=null&&Math.Abs((recent.Observed.Value-time).Ticks)<=Math.Abs((observed-time).Ticks))return recent;
        command.Parameters.AddWithValue("$sample",observed.ToUnixTimeMilliseconds());
        string value=query.Metric switch{"ram"=>"memory","gpu"=>"usage",_=>"cpu"};
        command.CommandText=$"SELECT name,pid,start,{value}"+(query.Metric=="gpu"?",NULL,NULL,NULL":PerformanceHistory.HasHandleColumns(db)?",memory,handles,parent_ended":",memory,NULL,NULL")+$" FROM {table} WHERE t=$sample{device} ORDER BY {value} DESC LIMIT 45";
        using var reader=command.ExecuteReader();var rows=new List<PerformanceFact>();
        while(reader.Read())
        {
            cancel.ThrowIfCancellationRequested();
            long? handles=reader.IsDBNull(5)?null:reader.GetInt64(5);bool? ended=reader.IsDBNull(6)?null:reader.GetInt64(6)!=0;
            rows.Add(new(observed,reader.GetString(0),reader.GetInt32(1),reader.IsDBNull(3)?null:reader.GetDouble(3),null,1,
                $"Started {new DateTime(reader.GetInt64(2),DateTimeKind.Utc):O}"+(reader.IsDBNull(4)?"":" · "+MainWindow.Fmt(reader.GetInt64(4))+" working set")+Marks(handles,ended)){Started=reader.GetInt64(2),Handles=handles,ParentEnded=ended});
        }
        return new(time,observed,rows.ToArray(),$"Observed {observed.ToLocalTime():G} · selected heavy apps; incomplete coverage, not proof of cause.");
    }
    // The recorded sample nearest a moment (within 3 s): the recent hour first, then saved history.
    internal static PerformanceSample SampleAt(DateTimeOffset time,CancellationToken cancel=default,string source=null,PerformanceSample[] live=null)
    {
        var recent=(live??[]).Where(x=>Math.Abs((x.Time-time).TotalSeconds)<=3).MinBy(x=>Math.Abs((x.Time-time).Ticks));
        if(recent!=null)return recent;
        string path=source??PerformanceHistory.FilePath;
        if(!File.Exists(path))return null;
        cancel.ThrowIfCancellationRequested();
        SqliteRuntime.Ensure();using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());db.Open();
        using var command=db.CreateCommand();command.CommandText="PRAGMA query_only=ON;";command.ExecuteNonQuery();
        long at=time.ToUnixTimeMilliseconds();
        command.CommandText="SELECT data FROM samples WHERE t BETWEEN $from AND $to ORDER BY abs(t-$at) LIMIT 1";
        command.Parameters.AddWithValue("$from",at-3000);command.Parameters.AddWithValue("$to",at+3000);command.Parameters.AddWithValue("$at",at);
        return command.ExecuteScalar() is string data?System.Text.Json.JsonSerializer.Deserialize<PerformanceSample>(data):null;
    }
    // MONITOR-34: the contents of a marker's card. A CPU spike lists what was measured in that same second;
    // older history and the other graphs fall back to the nearest app snapshot, labelled as such.
    internal static PerformanceSpikeDetail Detail(PerformanceQuery query,PerformanceFact marker,CancellationToken cancel=default,string source=null,PerformanceSample[] live=null,PerformanceProcessSnapshot[] liveApps=null,string activitySource=null)
    {
        var time=marker.PeakAt==default?marker.Time:marker.PeakAt;
        if(marker.Name!="Usage spike"||query.Metric=="disk")return new(time,query.Metric,marker.Peak,[],null,[],null);
        var sample=query.Metric=="cpu"?SampleAt(time,cancel,source,live):null;
        var shares=new List<SpikeShare>();string note;
        if(sample is {CpuApps:{} measured,Cpu:{} total})
        {
            shares.AddRange(measured.Select(x=>new SpikeShare(x.Name,x.Pid,x.Usage,null)));
            double processes=sample.CpuProcesses??measured.Sum(x=>x.Usage),drivers=sample.CpuDrivers??0;
            double other=processes-measured.Sum(x=>x.Usage),missing=total-processes-drivers;
            if(other>=0.5)shares.Add(new("Other processes",null,Math.Round(other,1),"Each under 1% or below the top five",true));
            if(drivers>=0.5)shares.Add(new("Drivers and interrupts",null,Math.Round(drivers,1),"Deferred procedure calls and interrupts: hardware and driver work",true));
            if(missing>=1)shares.Add(new("Not attributed",null,Math.Round(missing,1),"Processes that started and ended within that second, or a timing difference between the two readings",true));
            note="Measured over the same second as the total.";
        }
        else
        {
            var moment=Moment(query,time,cancel,source,liveApps);
            shares.AddRange(moment.Apps.Take(6).Select(x=>new SpikeShare(x.Name,x.Pid,x.Average??0,null)));
            note=(query.Metric=="cpu"?"Recorded before per-second attribution: the nearest app snapshot, which averages up to 10 seconds and lists only the heaviest apps. ":"")+moment.Status;
        }
        var (ended,endedNote)=query.Metric=="cpu"?Ended(time,cancel,activitySource):([],null);
        return new(time,query.Metric,marker.Peak??sample?.Cpu,shares.ToArray(),note,ended,endedNote);
    }
    // Programs the app activity recorder saw end around a moment (ACTIVITY-03 store, read only).
    static (SpikeShare[] Rows,string Note) Ended(DateTimeOffset time,CancellationToken cancel,string activitySource)
    {
        string path=activitySource??ActivityRecorder.FilePath;
        if(!File.Exists(path))return([],"Turn on Record app activity (Settings > Startup) to also list programs that ended around a spike.");
        try
        {
            using var db=ActivityRecorder.Open(path,true);
            double mhz=1000;
            using(var meta=db.CreateCommand()){meta.CommandText="SELECT value FROM meta WHERE key='tsc_mhz'";if(meta.ExecuteScalar() is {} v and not DBNull)mhz=Convert.ToDouble(v,System.Globalization.CultureInfo.InvariantCulture);}
            using var command=db.CreateCommand();long at=time.ToUnixTimeMilliseconds();
            command.CommandText="SELECT path,pid,start,exit,cycles FROM processes WHERE exit BETWEEN $from AND $to AND start<=$at ORDER BY cycles DESC LIMIT 5";
            command.Parameters.AddWithValue("$from",at-5000);command.Parameters.AddWithValue("$to",at+60000);command.Parameters.AddWithValue("$at",at+1000);
            using var reader=command.ExecuteReader();var rows=new List<SpikeShare>();
            while(reader.Read())
            {
                cancel.ThrowIfCancellationRequested();
                double seconds=reader.GetInt64(4)/(mhz*1e6),lived=Math.Max(0.001,(reader.GetInt64(3)-reader.GetInt64(2))/1000d);
                double share=Math.Min(100,seconds/lived/Environment.ProcessorCount*100);
                rows.Add(new(Path.GetFileNameWithoutExtension(reader.GetString(0)),reader.GetInt32(1),Math.Round(share,1),$"Ran {lived:0.#} s, used {seconds:0.##} s of CPU time; ended {DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)).ToLocalTime():T}"));
            }
            return(rows.ToArray(),rows.Count==0?"The app activity recorder saw no program end around this moment.":null);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or SqliteException or FormatException or InvalidCastException)
        {return([],"App activity history unavailable: "+ex.Message);}
    }
    static string Marks(long? handles,bool? ended)=>(handles is {} held?$" · {held:N0} handles":"")+(ended==true?" · parent ended":"");
}
