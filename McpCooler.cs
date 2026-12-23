using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using FileExplorer.Thermals;

namespace FileExplorer;

// THERM-21: the cooler through Pathweft's MCP. get_cooler reads cooler_status; set_cooler and set_cooler_curve show
// Pathweft's review window with each setting before and after, and change nothing unless the owner presses Apply. The
// hardware service then applies the change (or refuses it: THRM running, a gear the controller cannot select, an
// invalid curve) and Pathweft reads cooler_status back: Confirmed, Not confirmed, Not applied, Nothing to change or Declined.
internal static partial class McpTools
{
    static readonly string[] CoolerBooleans=["enabled","gear_light","power_on_start","suspend_turn_off","follow_cooler_button","laptop_follow","learning","flydigi_compat"];
    const int CoolerShareCodeMax=CoolerClient.MaxShareCode;
    static readonly string[] DayShort=["Sun","Mon","Tue","Wed","Thu","Fri","Sat"];

    // THERM-32: a schedule in one line: on or off, then each rule as name, days, start-end and curve.
    static string ScheduleText(CoolerConfigInfo c,CoolerScheduleInfo s)=>(s.Enabled?"on":"off")+(s.Rules.Length==0?"; no periods":"; "+string.Join("; ",s.Rules.Select(r=>
        $"{r.Name} {(r.Weekdays.Length==7?"every day":string.Join(" ",r.Weekdays.Select(d=>DayShort[d])))} {r.Start}-{r.End} {c.Profiles.FirstOrDefault(p=>p.Id==r.Profile)?.Name??r.Profile}{(r.Enabled?"":" (off)")}")));

    // THERM-32: set_cooler schedule; curves by id or name; the service normalizes the rest as THRM does.
    static CoolerScheduleInfo ScheduleArgument(CoolerConfigInfo c,JsonElement raw)
    {
        if(raw.ValueKind!=JsonValueKind.Object)throw new ArgumentException("schedule is {enabled, rules: [{name, enabled, weekdays, start, end, profile}]}");
        bool enabled=raw.TryGetProperty("enabled",out var e)?e.ValueKind switch{JsonValueKind.True=>true,JsonValueKind.False=>false,_=>throw new ArgumentException("schedule.enabled is true or false")}:c.Schedule.Enabled;
        var rules=new List<CoolerScheduleRule>();
        if(raw.TryGetProperty("rules",out var list))
        {
            if(list.ValueKind!=JsonValueKind.Array)throw new ArgumentException("schedule.rules is a list of rules");
            foreach(var r in list.EnumerateArray())
            {
                if(r.ValueKind!=JsonValueKind.Object)throw new ArgumentException("each schedule rule is an object");
                string Str(string k)=>r.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
                string p=Str("profile");
                var curve=p==null?c.Active:c.Profiles.FirstOrDefault(x=>x.Id==p)??c.Profiles.FirstOrDefault(x=>string.Equals(x.Name,p,StringComparison.OrdinalIgnoreCase))
                    ??throw new ArgumentException("Unknown curve "+p+"; the curves are "+string.Join(", ",c.Profiles.Select(x=>$"{x.Name} ({x.Id})")));
                int[] days=r.TryGetProperty("weekdays",out var d)&&d.ValueKind==JsonValueKind.Array?d.EnumerateArray().Select(x=>x.TryGetInt32(out int n)&&n is >=0 and <=6?n:throw new ArgumentException("weekdays are 0 (Sunday) to 6")).ToArray():[];
                rules.Add(new(Str("id"),Str("name")??"",!r.TryGetProperty("enabled",out var on)||on.ValueKind!=JsonValueKind.False,days,Str("start")??"00:00",Str("end")??"23:59",curve?.Id));
            }
        }
        else rules.AddRange(c.Schedule.Rules);
        return new(enabled,rules.ToArray());
    }
    static readonly Dictionary<string,string[]> CoolerChoices=new()
    {
        ["mode"]=CoolerClient.Modes,["gear"]=CoolerClient.Gears,["level"]=CoolerClient.Levels,["temp_source"]=["max","cpu","gpu"],
        ["lights"]=CoolerClient.Lights.Select(l=>l.Id).ToArray(),["light_speed"]=["slow","medium","fast"],["smart_start_stop"]=CoolerClient.StartStop,
        ["learning_bias"]=CoolerClient.LearningBiases,
    };

    static async Task<CoolerInfo> CoolerStatus(CancellationToken cancel)=>await CoolerClient.StatusAsync(cancel)
        ??throw new InvalidOperationException(HardwareClient.Shared.LastError??"The Pathweft hardware service is not running");

    static async Task<object> GetCooler(CancellationToken cancel)
    {
        var info=await CoolerStatus(cancel);
        return new
        {
            status="Pathweft's cooler control in its hardware service (Flydigi BS2, BS2 Pro, BS3, BS3 Pro). state: off (control is off), connected, no_device, thrm_running (THRM drives the cooler; Pathweft leaves it alone) or suspended (asleep). config holds the settings: mode (curve, gear, fixed), the fan curves ([°C, RPM] points with THRM's learned offsets), the gears' RPM, lights and device options. Read-only.",
            cooler=info.Raw
        };
    }

    // THERM-45: mirror CoolerLights.Normalize (ported from THRM internal/types/types.go) and
    // CoolerConfig.NormalizeGearRpm so the proposal is exactly what the service will store.
    static int[][] CoolerRows(JsonElement? raw,int width,int? count,string error)
    {
        if(raw is not {ValueKind:JsonValueKind.Array} list || count is int n && list.GetArrayLength()!=n)
            throw new ArgumentException(error);
        return list.EnumerateArray().Select(row=>
        {
            if(row.ValueKind!=JsonValueKind.Array||row.GetArrayLength()!=width)throw new ArgumentException(error);
            return row.EnumerateArray().Select(x=>x.ValueKind==JsonValueKind.Number&&x.TryGetInt32(out int v)?v:throw new ArgumentException(error)).ToArray();
        }).ToArray();
    }

    static int[][] NormalizeCoolerBands(int[][] rows)
    {
        var result=new List<int[]>();
        foreach(var row in rows.Take(5))
        {
            int min=result.Count==0?0:Math.Max(Math.Min(row[0],110),result[^1][0]+1);
            if(min>110)break;
            result.Add([min,row[1] is >=1 and <=5?row[1]:1]);
        }
        return result.Count==0?[[0,1],[71,2],[81,3]]:result.ToArray();
    }

    static int[][] NormalizeCoolerGearRpm(int[][] rows)
    {
        int last=0;
        for(int g=0;g<4;g++)
            for(int l=0;l<3;l++)
                rows[g][l]=last=Math.Max(last,Math.Clamp(rows[g][l]>0?rows[g][l]:CoolerClient.DefaultGearRpm[g][l],800,CoolerClient.MaxRpm));
        return rows;
    }

    static string CoolerRowsText(int[][] rows)=>"["+string.Join(", ",rows.Select(r=>"["+string.Join(", ",r.Select(v=>v.ToString(CultureInfo.InvariantCulture)))+"]"))+"]";
    static int[][] CoolerBandRows(CoolerConfigInfo c)=>c.Bands.Select(b=>new[]{b.MinTemp,b.Preset}).ToArray();
    static bool CoolerRawInteger(JsonElement value,int expected)=>value.ValueKind==JsonValueKind.Number&&value.TryGetInt32(out int n)&&n==expected;

    static bool CoolerRawRows(JsonElement config,string key,int[][] expected,bool bands)
    {
        if(!config.TryGetProperty(key,out var rows)||rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()!=expected.Length)return false;
        for(int i=0;i<expected.Length;i++)
        {
            var row=rows[i];
            if(bands)
            {
                if(row.ValueKind!=JsonValueKind.Object||!row.TryGetProperty("min_temp",out var min)||!CoolerRawInteger(min,expected[i][0])
                    ||!row.TryGetProperty("preset",out var preset)||!CoolerRawInteger(preset,expected[i][1]))return false;
            }
            else
            {
                if(row.ValueKind!=JsonValueKind.Array||row.GetArrayLength()!=expected[i].Length)return false;
                for(int j=0;j<expected[i].Length;j++)if(!CoolerRawInteger(row[j],expected[i][j]))return false;
            }
        }
        return true;
    }

    // The current value of a set_cooler field, as text, from cooler_status's settings.
    static string CoolerValue(CoolerConfigInfo c,string key)=>key switch
    {
        "enabled"=>c.Enabled?"on":"off","mode"=>c.Mode,"gear"=>c.Gear,"level"=>c.Level,"rpm"=>c.FixedRpm.ToString(CultureInfo.InvariantCulture),
        "profile"=>c.Active?.Name??c.ActiveProfile,"temp_source"=>c.TempSource,"lights"=>c.Lights,"brightness"=>c.Brightness.ToString(CultureInfo.InvariantCulture),
        "bands"=>CoolerRowsText(CoolerBandRows(c)),"gear_rpm"=>CoolerRowsText(c.GearRpm),"band_hysteresis"=>c.BandHysteresis.ToString(CultureInfo.InvariantCulture),
        "light_speed"=>c.LightSpeed,"colours"=>string.Join(" ",c.Colours).ToUpperInvariant(),"gear_light"=>c.GearLight?"on":"off","power_on_start"=>c.PowerOnStart?"on":"off",
        "smart_start_stop"=>c.SmartStartStop,"suspend_turn_off"=>c.SuspendTurnOff?"on":"off","follow_cooler_button"=>c.FollowCoolerButton?"on":"off","laptop_follow"=>c.LaptopFollow?"on":"off",
        "learning"=>c.Learning?"on":"off","learning_bias"=>c.LearningBias,"flydigi_compat"=>c.FlydigiCompat?"on":"off","schedule"=>ScheduleText(c,c.Schedule),_=>null
    };

    // Audit issue 92: Space Station compatibility as it is on the device entries, not only the saved switch, so off asked again
    // while entries still carry it is a change (and is confirmed only once none does).
    static string FlydigiText(CoolerInfo i)
    {
        bool on=i.Config?.FlydigiCompat==true;
        if(i.Flydigi is not {Supported:true,Nodes:>0} f)return on?"on":"off";
        if(!on&&f.Applied>0)return $"off, but {f.Applied} of {f.Nodes} device entries still carry it";
        if(on&&f.Applied<f.Nodes)return $"on in {f.Applied} of {f.Nodes} device entries";
        return on?"on":"off";
    }

    static async Task<object> SetCooler(Arguments arguments,CancellationToken cancel)
    {
        var info=await CoolerStatus(cancel);
        var c=info.Config??throw new InvalidOperationException("The hardware service sent no cooler settings");
        var fields=new Dictionary<string,object>();var wanted=new Dictionary<string,string>();CoolerScheduleInfo sentSchedule=null;
        foreach(var key in Allowed["set_cooler"].Where(arguments.Has))
        {
            if(CoolerBooleans.Contains(key)){bool on=arguments.Flag(key);fields[key]=on;wanted[key]=on?"on":"off";}
            else if(CoolerChoices.TryGetValue(key,out var choices))
            {
                string v=arguments.Text(key,max:20);
                if(!choices.Contains(v))throw new ArgumentException($"{key} must be one of {string.Join(", ",choices)}");
                fields[key]=v;wanted[key]=v;
            }
            else if(key=="rpm"){int rpm=arguments.Integer(key,0,0,CoolerClient.MaxRpm);fields[key]=rpm;wanted[key]=rpm.ToString(CultureInfo.InvariantCulture);}
            else if(key=="brightness"){int b=arguments.Integer(key,0,0,100);fields[key]=b;wanted[key]=b.ToString(CultureInfo.InvariantCulture);}
            else if(key=="profile")
            {
                string p=arguments.Text(key,max:64);
                var curve=c.Profiles.FirstOrDefault(x=>x.Id==p)??c.Profiles.FirstOrDefault(x=>string.Equals(x.Name,p,StringComparison.OrdinalIgnoreCase))
                    ??throw new ArgumentException("Unknown curve; the curves are "+string.Join(", ",c.Profiles.Select(x=>$"{x.Name} ({x.Id})")));
                fields[key]=curve.Id;wanted[key]=curve.Name;
            }
            else if(key=="colours")
            {
                var raw=arguments.Raw(key);
                if(raw is not {ValueKind:JsonValueKind.Array} list||list.GetArrayLength() is <1 or >6||list.EnumerateArray().Any(x=>x.ValueKind!=JsonValueKind.String||!IsHex(x.GetString())&&!IsAccent(x.GetString())))
                    throw new ArgumentException("colours must be a list of 1 to 6 hex colours such as FF8000 or accent tokens");
                var colours=list.EnumerateArray().Select(x=>x.GetString()).Select(x=>IsAccent(x)?"accent":x.TrimStart('#').ToUpperInvariant()).ToArray();
                fields[key]=colours;wanted[key]=string.Join(" ",colours).ToUpperInvariant();
                static bool IsAccent(string s)=>string.Equals(s,"accent",StringComparison.OrdinalIgnoreCase);
            }
            else if(key is "bands" or "gear_rpm")
            {
                int[][] matrix=key=="bands"
                    ? NormalizeCoolerBands(CoolerRows(arguments.Raw(key),2,null,"bands is a list of [min_temp, preset]"))
                    : NormalizeCoolerGearRpm(CoolerRows(arguments.Raw(key),3,4,"gear_rpm is four lists of three RPM values"));
                fields[key]=matrix;wanted[key]=CoolerRowsText(matrix);
            }
            else if(key=="band_hysteresis")
            {
                if(arguments.Raw(key) is not {ValueKind:JsonValueKind.Number} h||!h.TryGetInt32(out int n)||n is <0 or >10)
                    throw new ArgumentException("band_hysteresis is 0..10");
                fields[key]=n;wanted[key]=n.ToString(CultureInfo.InvariantCulture);
            }
            else if(key=="schedule")
            {
                var schedule=ScheduleArgument(c,arguments.Raw(key)??default);
                fields[key]=schedule.Request();wanted[key]=ScheduleText(c,schedule);sentSchedule=schedule;
            }
        }
        if(fields.Count==0)throw new ArgumentException("Give at least one setting to change");
        if(fields.ContainsKey("flydigi_compat")&&fields.Count>1)throw new ArgumentException("Space Station compatibility is changed on its own; send the other settings separately.");
        if(fields.TryGetValue("level",out _)&&!fields.ContainsKey("gear"))wanted["gear"]=c.Gear;
        var rows=wanted.Where(w=>fields.ContainsKey(w.Key)).Select(w=>new CoolerChangeWindow.Change(w.Key,w.Key=="flydigi_compat"?FlydigiText(info):CoolerValue(c,w.Key),w.Value)).ToArray();
        var shown=new{state=info.State,model=info.Model,changes=rows.Select(r=>new{setting=r.Setting,before=r.Before,proposed=r.After}).ToArray()};
        if(rows.All(r=>r.Before==r.After))
        {
            var readback=rows.ToDictionary(r=>r.Setting,r=>r.Before);
            if (!(fields.ContainsKey("colours") || fields.ContainsKey("lights")) || !CoolerClient.AccentRepairNeeded(c))
                return McpReview.Answer("Nothing to change","The cooler is already set like this.",shown,readback);

            const string setting = "Windows accent follower";
            const string pending = "Needs activation", active = "Armed (sign-in setting unchanged)";
            CoolerChangeWindow.Change[] localRows = [new(setting, pending, active)];
            var localReview = new { state = info.State, model = info.Model, changes = localRows.Select(r => new { setting = r.Setting, before = r.Before, proposed = r.After }).ToArray() };
            var (repair, expired) = await McpReview.Show(t => CoolerChangeWindow.AskLocalRepair(info, localRows, t), cancel);
            return repair == null
                ? McpReview.Answer("Declined", Unanswered(expired, cancel), localReview, new Dictionary<string, string> { [setting] = pending })
                : McpReview.Answer(repair.State, repair.Detail, localReview, repair.LocalState == null ? null : new Dictionary<string, string> { [setting] = repair.LocalState });
        }
        var (outcome,timedOut)=await McpReview.Show(t=>CoolerChangeWindow.Ask("Change the cooler settings?",info,rows,()=>CoolerClient.SetAsync(fields,CancellationToken.None),
            after=>after.Config is {} a&&wanted.All(w=>w.Key switch
            {
                "schedule"=>a.Schedule.Enabled==sentSchedule.Enabled&&a.Schedule.Rules.Length==sentSchedule.Rules.Length,
                "flydigi_compat"=>FlydigiText(after)==w.Value,
                "bands"=>CoolerRawRows(a.Raw,w.Key,(int[][])fields[w.Key],bands:true),
                "gear_rpm"=>CoolerRawRows(a.Raw,w.Key,(int[][])fields[w.Key],bands:false),
                "band_hysteresis"=>a.Raw.TryGetProperty(w.Key,out var h)&&CoolerRawInteger(h,(int)fields[w.Key]),
                _=>CoolerValue(a,w.Key)==w.Value,
            }),t),cancel);
        if(outcome==null)return McpReview.Answer("Declined",Unanswered(timedOut,cancel),shown,rows.ToDictionary(r=>r.Setting,r=>r.Before));
        return McpReview.Answer(outcome.State,outcome.Detail,shown,outcome.After?.Config is {} cfg?wanted.Keys.ToDictionary(k=>k,k=>CoolerValue(cfg,k)):null);
    }

    static bool IsHex(string s)=>s!=null&&s.TrimStart('#') is {Length:6} h&&h.All(Uri.IsHexDigit);
    static string PointsText(int[][] points)=>points==null?"none":string.Join(", ",points.Select(p=>$"{p[0]}°C {p[1]:N0}"));

    static async Task<object> SetCoolerCurve(Arguments arguments,CancellationToken cancel)
    {
        var info=await CoolerStatus(cancel);
        var c=info.Config??throw new InvalidOperationException("The hardware service sent no cooler settings");
        // THERM-32: share codes. Export changes nothing, so it needs no review; an import is reviewed like any other change.
        bool export=arguments.Has("export")&&arguments.Flag("export");string importCode=arguments.Text("import_code",max:CoolerShareCodeMax)?.Trim();
        if(export||importCode!=null)
        {
            if(export&&importCode!=null||new[]{"profile","name","points","activate","delete"}.Any(arguments.Has))throw new ArgumentException("export and import_code each go alone");
            if(export)return new{state="Exported",code=await CoolerClient.ExportCodeAsync(cancel),curves=c.Profiles.Select(p=>p.Name).ToArray(),active=c.Active?.Name};
            if(!importCode.StartsWith("B2C1.",StringComparison.Ordinal))throw new ArgumentException("import_code is a share code starting with B2C1.");
            // Audit issue 99: the review shows the curves the code adds, with their points, and the curve it makes active.
            CoolerImportPreview preview;
            try{preview=await CoolerClient.PreviewCodeAsync(importCode,cancel);}
            catch(InvalidOperationException e){return McpReview.Answer("Not applied",e.Message,new{state=info.State},null);}
            if(preview==null)throw new InvalidOperationException("The hardware service sent no import preview");
            var importRows=preview.Added.Select(p=>new CoolerChangeWindow.Change("curve "+p.Name,"new curve",PointsText(p.Points)))
                .Append(new CoolerChangeWindow.Change("active curve",c.Active?.Name,preview.Active)).ToArray();
            var importShown=new{state=info.State,changes=importRows.Select(r=>new{setting=r.Setting,before=r.Before,proposed=r.After}).ToArray()};
            var (imported,importTimedOut)=await McpReview.Show(t=>CoolerChangeWindow.Ask("Import these fan curves?",info,importRows,
                ()=>CoolerClient.ImportCodeAsync(importCode,CancellationToken.None),
                after=>after.Config is {} a&&a.Profiles.Length==c.Profiles.Length+preview.Added.Length&&a.Active?.Name==preview.Active,t),cancel);
            if(imported==null)return McpReview.Answer("Declined",Unanswered(importTimedOut,cancel),importShown,null);
            var added=imported.After?.Config?.Profiles.Where(p=>c.Profiles.All(o=>o.Id!=p.Id)).Select(p=>new{profile=p.Id,name=p.Name,points=p.Points}).ToArray();
            return McpReview.Answer(imported.State,imported.Detail,importShown,added==null?null:new{added,active=imported.After.Config.Active?.Name});
        }
        string profile=arguments.Text("profile",max:64),name=arguments.Text("name",max:40)?.Trim();
        bool delete=arguments.Has("delete")&&arguments.Flag("delete"),activate=arguments.Has("activate")&&arguments.Flag("activate");
        var curve=profile==null?null:c.Profiles.FirstOrDefault(x=>x.Id==profile)??c.Profiles.FirstOrDefault(x=>string.Equals(x.Name,profile,StringComparison.OrdinalIgnoreCase))
            ??throw new ArgumentException("Unknown curve; the curves are "+string.Join(", ",c.Profiles.Select(x=>$"{x.Name} ({x.Id})")));
        int[][] points=null;
        if(arguments.Raw("points") is {} raw)
        {
            if(raw.ValueKind!=JsonValueKind.Array||raw.GetArrayLength() is <2 or >32||raw.EnumerateArray().Any(p=>p.ValueKind!=JsonValueKind.Array||p.GetArrayLength()!=2||p.EnumerateArray().Any(x=>!x.TryGetInt32(out _))))
                throw new ArgumentException("points must be 2 to 32 [temp_c, rpm] pairs");
            points=raw.EnumerateArray().Select(p=>p.EnumerateArray().Select(x=>x.GetInt32()).ToArray()).ToArray();
            for(int i=0;i<points.Length;i++)
            {
                if(points[i][0] is <0 or >110||points[i][1] is <0 or >CoolerClient.MaxRpm)throw new ArgumentException("points need 0 to 110 °C and 0 to 5,000 RPM");
                if(i>0&&(points[i][0]<=points[i-1][0]||points[i][1]<points[i-1][1]))throw new ArgumentException("points need rising temperatures and speeds that never fall");
            }
        }
        if(delete&&(curve==null||points!=null||name!=null||activate))throw new ArgumentException("delete takes profile only");
        if(!delete&&curve==null&&points==null)throw new ArgumentException("A new curve needs points; give profile to change an existing one");
        if(delete&&c.Profiles.Length==1)return McpReview.Answer("Not applied","The last curve cannot be deleted.",new{profile=curve.Name},null);
        var rows=new List<CoolerChangeWindow.Change>();
        if(delete)rows.Add(new("curve "+curve.Name,PointsText(curve.Points),"deleted"));
        else
        {
            if(points!=null)rows.Add(new("curve "+(curve?.Name??name??"Curve"),curve==null?"new curve":PointsText(curve.Points),PointsText(points)));
            if(name!=null&&curve!=null)rows.Add(new("name",curve.Name,name));
            if(activate)rows.Add(new("active curve",c.Active?.Name,curve?.Name??name??"Curve"));
        }
        var shown=new{state=info.State,changes=rows.Select(r=>new{setting=r.Setting,before=r.Before,proposed=r.After}).ToArray()};
        if(rows.Count==0||rows.All(r=>r.Before==r.After))return McpReview.Answer("Nothing to change","The curve is already like this.",shown,null);
        var fields=new Dictionary<string,object>();
        if(curve!=null)fields["profile"]=curve.Id;
        if(name!=null)fields["name"]=name;
        if(points!=null)fields["points"]=points;
        if(activate)fields["activate"]=true;
        if(delete)fields["delete"]=true;
        string created=null;
        var (outcome,timedOut)=await McpReview.Show(t=>CoolerChangeWindow.Ask(delete?"Delete this fan curve?":curve==null?"Add this fan curve?":"Change this fan curve?",info,rows.ToArray(),
            async()=>{var answer=await CoolerClient.CurveAsync(fields,CancellationToken.None);created=answer?.Profile;return answer;},
            after=>after.Config is {} a&&(delete?a.Profiles.All(p=>p.Id!=curve.Id)
                :a.Profiles.FirstOrDefault(p=>p.Id==(curve?.Id??created)) is {} now&&(points==null||now.Points.Length==points.Length&&now.Points.Zip(points).All(z=>z.First.SequenceEqual(z.Second)))&&(name==null||now.Name==name)&&(!activate||a.ActiveProfile==now.Id)),t),cancel);
        if(outcome==null)return McpReview.Answer("Declined",Unanswered(timedOut,cancel),shown,null);
        var result=outcome.After?.Config?.Profiles.FirstOrDefault(p=>p.Id==(curve?.Id??created));
        return McpReview.Answer(outcome.State,outcome.Detail,shown,result==null?null:new{profile=result.Id,name=result.Name,points=result.Points,active=outcome.After.Config.ActiveProfile==result.Id});
    }
}

// THERM-21: a cooler change asked for through the MCP: each setting before → after as chips. Apply sends the change to
// the hardware service, then reads cooler_status back; the result is Confirmed, Partly applied, Not confirmed or Not applied,
// never retried.
internal sealed class CoolerChangeWindow : Window
{
    internal sealed record Change(string Setting,string Before,string After);
    internal sealed record Outcome(string State,string Detail,CoolerInfo After,string LocalState=null)
    {
        internal string Tone=>State=="Confirmed"?"NetworkAllowed":State=="Not applied"?"TransferWarn":"RiskHigh";
    }
    readonly Func<Task<Outcome>> applyChange;
    readonly bool localOnly;
    readonly StackPanel result=new();
    readonly Button apply=new(){Content="Apply",MinHeight=34,MinWidth=110,Margin=new(0,0,8,0)},cancel=new(){Content="Cancel",MinHeight=34,MinWidth=92,IsCancel=true,IsDefault=true};
    internal Outcome Result{get;private set;}
    internal Task Applying{get;private set;}=Task.CompletedTask;
    internal string[] Rows{get;}
#if DEBUG
    internal static Func<CoolerChangeWindow,Task> ShownForVerification;
    internal Task ApplyForVerification(){ApplyNow();return Applying;}
#endif

    internal static Task<Outcome> Ask(string question,CoolerInfo info,Change[] changes,Func<Task<CoolerAnswer>> send,Func<CoolerInfo,bool> confirmed,CancellationToken cancel)
        => Show(new CoolerChangeWindow(question, info, changes,
            () => SendAndReadBack(send, () => CoolerClient.StatusAsync(CancellationToken.None), confirmed, CoolerClient.ReconcileAccentAsync)), cancel);

    internal static Task<Outcome> AskLocalRepair(CoolerInfo info, Change[] changes, CancellationToken cancel)
        => Show(new CoolerChangeWindow("Repair the Windows accent follower?", info, changes, async () =>
        {
            CoolerInfo current;
            try { current = await CoolerClient.StatusAsync(CancellationToken.None); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { return new("Not applied", ex.Message, null); }
            if (current?.Config?.UsesAccent != true)
                return new("Not applied", "The cooler no longer has a saved custom accent swatch, or its settings could not be read.", current);
            return await RepairLocalAccent(current, () => CoolerClient.ReconcileAccentAsync(current.Config, preserveSignIn: true),
                () => (ThermalsSettings.Read().CoolerAccent, Agent.IsReady, Agent.StartsWithWindows));
        }, localOnly: true), cancel);

    internal static async Task<Outcome> RepairLocalAccent(CoolerInfo current, Func<Task> repair,
        Func<(bool Flag, bool Ready, bool SignIn)> read)
    {
        string state = null, failure = null;
        try { await repair(); }
        catch (CoolerClient.AccentActivationException ex)
        {
            state = ex.RollbackFailed ? "Partly applied" : "Not applied";
            failure = ex.Message;
        }
        try
        {
            var actual = read();
            string local = $"Accent flag: {(actual.Flag ? "on" : "off")}; helper: {(actual.Ready ? "ready" : "not ready")}; Start with Windows: {(actual.SignIn ? "on" : "off")}";
            return new(state ?? (actual.Flag && actual.Ready ? "Confirmed" : "Not confirmed"),
                (failure == null ? "" : failure + " ") + local + ". No cooler setting was sent.", current, local);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Security.SecurityException or System.ComponentModel.Win32Exception)
        {
            return new(state ?? "Not confirmed", (failure == null ? "" : failure + " ")
                + "The local state could not be read back: " + ex.Message + ". No cooler setting was sent.", current);
        }
    }

    static async Task<Outcome> Show(CoolerChangeWindow window, CancellationToken cancel)
    {
#if DEBUG
        if(ShownForVerification!=null){await ShownForVerification(window);await window.Applying;return window.Result;}
#endif
        using var closing=cancel.Register(()=>window.Dispatcher.BeginInvoke(()=>{if(window.Applying.IsCompleted&&window.IsVisible)window.Close();}));
        window.ShowDialog();
        await window.Applying;
        return window.Result;
    }

    static string Label(string setting)=>setting switch
    {
        "enabled"=>"Pathweft controls the cooler","mode"=>"Mode","gear"=>"Gear","level"=>"Gear level","rpm"=>"Fixed speed (RPM)","profile"=>"Active curve",
        "temp_source"=>"Curve temperature","lights"=>"Lights","brightness"=>"Brightness","light_speed"=>"Light speed","colours"=>"Light colours",
        "gear_light"=>"Gear light","power_on_start"=>"Start with the PC","smart_start_stop"=>"Smart start/stop","suspend_turn_off"=>"Off while asleep","follow_cooler_button"=>"Follow the cooler's button","laptop_follow"=>"Laptop fans follow the cooler","learning"=>"Learn from the temperatures","learning_bias"=>"Learning bias","schedule"=>"Schedule","flydigi_compat"=>"Space Station compatibility",
        _=>char.ToUpperInvariant(setting[0])+setting[1..]
    };

    CoolerChangeWindow(string question,CoolerInfo info,Change[] changes,Func<Task<Outcome>> applyChange,bool localOnly=false)
    {
        this.applyChange=applyChange;this.localOnly=localOnly;
        Title="Cooler — Pathweft";Width=560;MinWidth=380;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;ShowInTaskbar=true;Topmost=true;
        var body=new StackPanel();var surface=new Border{Background=MainWindow.Tint(),Padding=new(20),Child=body};Content=surface;
        body.Children.Add(new TextBlock{Text=question,FontSize=18,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,8)});
        body.Children.Add(McpReview.Origin(McpReview.Asked));
        // Audit issue 99: a long list scrolls and long values (curve points, a schedule) wrap below the setting, so the active
        // row and the buttons stay on the screen.
        var list=new StackPanel();
        body.Children.Add(new ScrollViewer{Content=list,MaxHeight=Math.Max(200,SystemParameters.WorkArea.Height*0.45),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        list.Children.Add(MaintenanceDialogParts.Row(info.Model??"Cooler",CoolerClient.StateText(info.State),info.Model+" "+info.State,
            MaintenanceDialogParts.Pill(CoolerClient.StateText(info.State),info.State=="connected"?"NetworkAllowed":"Muted")));
        foreach(var c in changes)
        {
            string automation=$"{Label(c.Setting)}: {c.Before} → {c.After}",verdict=c.Before==c.After?"Unchanged":"Changes";
            list.Children.Add((c.Before?.Length??0)>40||(c.After?.Length??0)>40
                ?MaintenanceDialogParts.Row(Label(c.Setting),$"{c.Before??"none"}\n→ {c.After??"none"}",automation,MaintenanceDialogParts.Pill(verdict,"Accent"))
                :MaintenanceDialogParts.Row(Label(c.Setting),verdict,automation,
                    MaintenanceDialogParts.Pill(c.Before??"none","Muted"),MaintenanceDialogParts.Pill("→","Muted"),MaintenanceDialogParts.Pill(c.After??"none","Accent")));
        }
        Rows=changes.Select(c=>$"{Label(c.Setting)}: {c.Before} → {c.After}").ToArray();
        if(!localOnly&&info.State!="connected")result.Children.Add(MaintenanceDialogParts.Callout("The cooler is not under Pathweft's control now ("+CoolerClient.StateText(info.State)+"); the settings are saved and apply when it is.","Muted"));
        body.Children.Add(result);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,18,0,0)};
        apply.Style=cancel.Style=Application.Current?.TryFindResource("JobAction") as Style;
        apply.Click+=(_,_)=>ApplyNow();cancel.Click+=(_,_)=>Close();
        buttons.Children.Add(apply);buttons.Children.Add(cancel);body.Children.Add(buttons);
        AuxiliaryWindows.Prepare(this,surface);
        Loaded+=(_,_)=>cancel.Focus();
        Closing+=(_,e)=>{if(!Applying.IsCompleted)e.Cancel=true;};
    }

    void ApplyNow()
    {
        if(!apply.IsEnabled||Result!=null)return;
        Applying=ApplyAsync();
    }

    async Task ApplyAsync()
    {
        apply.IsEnabled=false;
        var working=MaintenanceDialogParts.Callout(localOnly ? "Repairing the local Windows accent follower…" : "Sending the change to the hardware service, then reading the cooler back…","Muted");result.Children.Add(working);
        Result=await applyChange();
        result.Children.Remove(working);
        result.Children.Add(MaintenanceDialogParts.Callout(Result.State+": "+Result.Detail,Result.Tone));
        apply.Visibility=Visibility.Collapsed;cancel.Content="Close";
    }

    internal static async Task<Outcome> SendAndReadBack(Func<Task<CoolerAnswer>> send, Func<Task<CoolerInfo>> readback,
        Func<CoolerInfo,bool> confirmed, Func<CoolerConfigInfo,Task> reconcile)
    {
        string failure=null,outcome=null,partly=null;
        try
        {
            var answer=await send();
            if(answer==null)return new("Not applied",(HardwareClient.Shared.LastError??"The Pathweft hardware service is not running")+"; nothing was sent.",null);
            outcome=answer.Outcome;
        }
        catch(InvalidOperationException error)
        {
            // A refusal (THRM running, a gear the controller cannot select, an invalid curve) changes nothing.
            // Audit issue 91: a refusal after the settings were saved is a partial result: it is read back like a success.
            if(error.Message.StartsWith(CoolerClient.PartlyApplied,StringComparison.Ordinal))partly=error.Message;
            else if(HardwareClient.Shared.LastError==error.Message&&error.InnerException==null)
                return new("Not applied","The hardware service refused the change: "+error.Message,null);
            else failure=error.Message;
        }
        catch(OperationCanceledException error){failure=error.Message;}
        CoolerInfo after;
        try{after=await readback();}
        catch(Exception error)when(error is InvalidOperationException or OperationCanceledException){return new(partly!=null?"Partly applied":"Not confirmed",(partly??failure??"")+" The cooler could not be read back: "+error.Message+". Pathweft does not try again.",null);}
        if(after==null)return new(partly!=null?"Partly applied":"Not confirmed",(partly!=null?partly+" ":"")+"The hardware service did not answer the read-back. Pathweft does not try again.",null);
        if(partly==null && after.Config is { } config)
            try{await reconcile(config);}
            catch(InvalidOperationException error){partly=error.Message;}
        if(partly!=null)return new("Partly applied",partly+(partly.EndsWith('.')?" ":". ")+"Read back from the hardware service; Pathweft does not try again.",after);
        if(confirmed(after))return new("Confirmed","Read back from the hardware service: "+(outcome=="applied"?"applied to the cooler.":outcome=="saved"?"saved; it applies while Pathweft controls a connected cooler.":"the settings match; the answer was lost, so whether the cooler took them now is not known."),after);
        return new("Not confirmed",(failure??"The service answered, but the settings read back differ")+". Pathweft does not try again.",after);
    }
}
