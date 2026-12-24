using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CsvHelper;
using CsvHelper.Configuration;
using Microsoft.Data.Sqlite;

namespace FileExplorer;

// CTRLD-01..05: Control D, a DNS filtering service. Pathweft reads the account's endpoints and the
// activity log (every DNS question an endpoint asked and what its profile decided) with a Read or Write token
// kept only in Windows Credential Manager, stores the log in controld.db in the profile folder and
// shows it in the Network view. CTRLD-07: a rule changes only after the owner applies it in a review,
// which needs a Write token. Requests go to api.controld.com and
// the account's analytics host over HTTPS; redirects are never followed.
internal sealed class ControlDException(string state,string message,int status=0,TimeSpan? retryAfter=null):Exception(message)
{
    // denied, rate-limited, unavailable, stale, network, invalid, no-token
    internal string State{get;}=state;
    internal int Status{get;}=status;
    internal TimeSpan? RetryAfter{get;}=retryAfter;
}

internal sealed record ControlDEndpoint(string Id,string Name){public override string ToString()=>Name;}
internal sealed record ControlDAccount(string Instance,ControlDEndpoint[] Endpoints);
// CTRLD-06: a profile in the Profile view's picker, read through one of the endpoints using it.
internal sealed record ControlDProfileChoice(string Profile,string Name,string Endpoint,string[] Endpoints){public override string ToString()=>Name;}
// CTRLD-07: a custom rule (Do: 0 block, 1 bypass, 2 spoof, 3 redirect; Status 1 on, 0 off; Group null = no folder).
internal sealed record ControlDRule(string Host,int Do,int Status,int? Group,string Comment);
internal sealed record ControlDFolder(int Id,string Name){public override string ToString()=>Name;}
internal sealed record ControlDDecision(long At,string Endpoint,string Domain,string Type,int Action,string Trigger,string Value,string Country,string Answers,string Profile);

internal static class ControlDApi
{
    // The real service; verification points these at a fake server on loopback and a test credential.
    internal static string TokenTarget="Pathweft/ControlD/ReadToken/v1";
    internal static Uri ApiBase=new("https://api.controld.com/");
    internal static Func<string,Uri> AnalyticsBase=instance=>new($"https://{instance}.analytics.controld.com/");
    internal const int Full=1000;
    const int MaxJson=4<<20,MaxCsv=16<<20;
    static readonly Regex InstancePattern=new("^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$",RegexOptions.CultureInvariant);
    static readonly Regex IdPattern=new("^[A-Za-z0-9_-]{1,64}$",RegexOptions.CultureInvariant);
    static readonly HttpClient http=new(new SocketsHttpHandler{AllowAutoRedirect=false,PooledConnectionLifetime=TimeSpan.FromMinutes(5),UseCookies=false})
        {Timeout=TimeSpan.FromSeconds(30),DefaultRequestHeaders={UserAgent={new ProductInfoHeaderValue("Pathweft","1")}}};

    // The saved API token (Read or Write; changes need Write), or null. It lives only in Credential Manager.
    internal static string Token()
    {
        try{return RemoteCredentials.Read(TokenTarget) is {Length:>0} token?token:null;}
        catch(System.ComponentModel.Win32Exception){return null;}
    }
    internal static bool HasToken=>Token()!=null;
    internal static void SaveToken(string token)
    {
        RemoteCredentials.Write(TokenTarget,"Control D",token.Trim());
        // CTRLD-07: a newly saved token may write; a refused change is asked again only with it.
        try{using var store=ControlDStore.Open();store.SetStatus(ControlDChanges.WriteDenied,null);}
        catch(Exception error)when(error is SqliteException or IOException or UnauthorizedAccessException){}
    }
    internal static void RemoveToken()=>RemoteCredentials.Delete(TokenTarget);

    static Task<byte[]> Get(Uri uri,string token,int limit,CancellationToken cancel)=>Send(HttpMethod.Get,uri,null,token,limit,cancel);

    // CTRLD-07: a change (POST, PUT or DELETE) is refused with 403 when the token can only read.
    internal static async Task<byte[]> Send(HttpMethod method,Uri uri,HttpContent content,string token,int limit,CancellationToken cancel)
    {
        using var request=new HttpRequestMessage(method,uri){Content=content};
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        HttpResponseMessage response;
        try{response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel);}
        catch(HttpRequestException error){throw new ControlDException("network","Control D could not be reached: "+error.Message);}
        catch(TaskCanceledException)when(!cancel.IsCancellationRequested){throw new ControlDException("network","Control D did not answer in time");}
        using(response)
        {
            int status=(int)response.StatusCode;
            async Task<byte[]> Read(int most)
            {
                await using var stream=await response.Content.ReadAsStreamAsync(cancel);
                var buffer=new MemoryStream();var chunk=new byte[81920];int read;
                while((read=await stream.ReadAsync(chunk,cancel))>0)
                {
                    if(buffer.Length+read>most)throw new ControlDException("invalid","Control D's answer is larger than Pathweft reads");
                    buffer.Write(chunk,0,read);
                }
                return buffer.ToArray();
            }
            if(status is >=200 and <300)return await Read(limit);
            if(status==403&&method!=HttpMethod.Get)
            {
                string said=null;
                try{using var error=JsonDocument.Parse(await Read(64<<10));if(error.RootElement.TryGetProperty("error",out var e)&&e.ValueKind==JsonValueKind.Object&&e.TryGetProperty("message",out var m)&&m.ValueKind==JsonValueKind.String)said=m.GetString();}
                catch(Exception ignored)when(ignored is JsonException or ControlDException or IOException or HttpRequestException){}
                throw new ControlDException("write-denied","Control D refused the change: the saved token can only read"+(said is {Length:>0}?" ("+said+")":""),status);
            }
            if(status is 401 or 403)throw new ControlDException("denied","Control D refused the token",status);
            if(status==429)
            {
                TimeSpan? retry=response.Headers.RetryAfter is {} after?after.Delta??(after.Date is {} date?(TimeSpan?)(date-DateTimeOffset.UtcNow):null):null;
                if(retry<TimeSpan.Zero)retry=TimeSpan.Zero;
                throw new ControlDException("rate-limited","Control D asked Pathweft to wait"+(retry is {} r?$" {Math.Ceiling(r.TotalSeconds):N0} seconds":""),status,retry??TimeSpan.FromMinutes(1));
            }
            if(status>=500)throw new ControlDException("stale",$"Control D is not answering (HTTP {status})",status);
            if(status is >=300 and <400)throw new ControlDException("unavailable",$"Control D redirected the request (HTTP {status}); redirects are not followed",status);
            throw new ControlDException("unavailable",$"Control D does not offer this (HTTP {status})",status);
        }
    }

    internal static async Task<JsonElement> Body(string path,string token,CancellationToken cancel)
    {
        var bytes=await Get(new Uri(ApiBase,path),token,MaxJson,cancel);
        try
        {
            using var document=JsonDocument.Parse(bytes);
            var root=document.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("success",out var ok)||ok.ValueKind!=JsonValueKind.True||!root.TryGetProperty("body",out var body)||body.ValueKind!=JsonValueKind.Object)
                throw new ControlDException("invalid","Control D's answer is not in the expected form");
            return body.Clone();
        }
        catch(JsonException){throw new ControlDException("invalid","Control D's answer is not JSON");}
    }

    // CTRLD-01: the account's analytics host and its endpoints.
    internal static async Task<ControlDAccount> Account(string token,CancellationToken cancel)
    {
        var user=await Body("users",token,cancel);
        string instance=null;
        if(user.TryGetProperty("org",out var org)&&org.ValueKind==JsonValueKind.Object&&org.TryGetProperty("stats_endpoint",out var orgStats)&&orgStats.ValueKind==JsonValueKind.String)instance=orgStats.GetString();
        else if(user.TryGetProperty("stats_endpoint",out var stats)&&stats.ValueKind==JsonValueKind.String)instance=stats.GetString();
        if(instance==null||!InstancePattern.IsMatch(instance))throw new ControlDException("invalid","Control D did not name the account's analytics region");
        var devices=await Body("devices?last_activity=1",token,cancel);
        var endpoints=new List<ControlDEndpoint>();
        if(devices.TryGetProperty("devices",out var list)&&list.ValueKind==JsonValueKind.Array)
            foreach(var device in list.EnumerateArray())
                if(device.ValueKind==JsonValueKind.Object&&device.TryGetProperty("PK",out var pk)&&pk.ValueKind==JsonValueKind.String&&IdPattern.IsMatch(pk.GetString()))
                    endpoints.Add(new(pk.GetString(),device.TryGetProperty("name",out var name)&&name.ValueKind==JsonValueKind.String&&name.GetString() is {Length:>0} text?text:pk.GetString()));
        return new(instance,endpoints.DistinctBy(e=>e.Id).ToArray());
    }

    // CTRLD-07: the profile an endpoint uses, by its key and name, and the names of every endpoint using it.
    internal static async Task<(string Id,string Name,string[] Endpoints)> ProfileOf(string token,string endpoint,CancellationToken cancel)
    {
        var uses=await ProfileUses(token,cancel);
        var own=uses.FirstOrDefault(u=>u.Device==endpoint);
        if(own.Profile==null)throw new ControlDException("invalid","Control D did not name the profile this endpoint uses");
        return(own.Profile,own.ProfileName is {Length:>0} n?n:own.Profile,uses.Where(u=>u.Profile==own.Profile).Select(u=>u.Name).Distinct().ToArray());
    }

    // CTRLD-06: every profile the account's endpoints use, by name, each with one endpoint to read it through and the
    // names of every endpoint using it; the profile of the main endpoint comes first.
    internal static ControlDProfileChoice[] ProfileChoices(IEnumerable<(string Device,string Name,string Profile,string ProfileName)> uses,string main)=>
        uses.GroupBy(u=>u.Profile).Select(g=>new ControlDProfileChoice(g.Key,g.Select(u=>u.ProfileName).FirstOrDefault(n=>n is {Length:>0})??g.Key,
                g.Any(u=>u.Device==main)?main:g.First().Device,g.Select(u=>u.Name).Distinct().ToArray()))
            .OrderBy(c=>c.Endpoint==main?0:1).ThenBy(c=>c.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();

    internal static async Task<List<(string Device,string Name,string Profile,string ProfileName)>> ProfileUses(string token,CancellationToken cancel)
    {
        var devices=await Body("devices",token,cancel);
        var uses=new List<(string Device,string Name,string Profile,string ProfileName)>();
        if(devices.TryGetProperty("devices",out var list)&&list.ValueKind==JsonValueKind.Array)
            foreach(var device in list.EnumerateArray())
            {
                if(device.ValueKind!=JsonValueKind.Object||!device.TryGetProperty("PK",out var pk)||pk.ValueKind!=JsonValueKind.String)continue;
                string profile=null,profileName=null;
                if(device.TryGetProperty("profile",out var p)&&p.ValueKind==JsonValueKind.Object&&p.TryGetProperty("PK",out var ppk)&&ppk.ValueKind==JsonValueKind.String)
                {profile=ppk.GetString();profileName=p.TryGetProperty("name",out var pn)&&pn.ValueKind==JsonValueKind.String?pn.GetString():null;}
                if(profile==null||!IdPattern.IsMatch(profile))continue;
                uses.Add((pk.GetString(),device.TryGetProperty("name",out var name)&&name.ValueKind==JsonValueKind.String&&name.GetString() is {Length:>0} text?text:pk.GetString(),profile,profileName));
            }
        return uses;
    }

    static int? Number(JsonElement element,string name)=>element.TryGetProperty(name,out var value)?value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt32(out int n)=>n,
        JsonValueKind.String when int.TryParse(value.GetString(),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int n)=>n,
        _=>null,
    }:null;

    // CTRLD-07: the profile's custom rules in every folder, keyed by hostname.
    internal static async Task<ControlDRule[]> Rules(string token,string profile,CancellationToken cancel)
    {
        if(!IdPattern.IsMatch(profile??""))throw new ControlDException("invalid","Unknown Control D profile");
        var body=await Body($"profiles/{profile}/rules/all",token,cancel);
        var rules=new List<ControlDRule>();
        if(body.TryGetProperty("rules",out var list)&&list.ValueKind==JsonValueKind.Array)
            foreach(var rule in list.EnumerateArray())
            {
                if(rule.ValueKind!=JsonValueKind.Object||!rule.TryGetProperty("PK",out var pk)||pk.ValueKind!=JsonValueKind.String||!rule.TryGetProperty("action",out var action)||action.ValueKind!=JsonValueKind.Object)continue;
                if(Number(action,"do") is not {} does)continue;
                rules.Add(new(pk.GetString().ToLowerInvariant(),does,Number(action,"status")??1,Number(rule,"group") is {} g&&g>0?g:null,
                    rule.TryGetProperty("comment",out var c)&&c.ValueKind==JsonValueKind.String?c.GetString():""));
            }
        return rules.ToArray();
    }

    // CTRLD-07: the profile's rule folders.
    internal static async Task<ControlDFolder[]> Folders(string token,string profile,CancellationToken cancel)
    {
        if(!IdPattern.IsMatch(profile??""))throw new ControlDException("invalid","Unknown Control D profile");
        var body=await Body($"profiles/{profile}/groups",token,cancel);
        var folders=new List<ControlDFolder>();
        if(body.TryGetProperty("groups",out var list)&&list.ValueKind==JsonValueKind.Array)
            foreach(var group in list.EnumerateArray())
                if(group.ValueKind==JsonValueKind.Object&&Number(group,"PK") is {} id&&id>0)
                    folders.Add(new(id,group.TryGetProperty("group",out var g)&&g.ValueKind==JsonValueKind.String?g.GetString():group.TryGetProperty("name",out var n)&&n.ValueKind==JsonValueKind.String?n.GetString():$"Folder {id}"));
        return folders.ToArray();
    }

    static readonly Regex HostPattern=new(@"^(?:\*\.)?[a-z0-9_](?:[a-z0-9_-]{0,62})(?:\.[a-z0-9_](?:[a-z0-9_-]{0,62}))*$",RegexOptions.CultureInvariant);
    internal static bool ValidHost(string host)=>host is {Length:>0 and <=253}&&HostPattern.IsMatch(host);

    // CTRLD-07: writes one rule (POST when the profile has none for the hostname, PUT when it has) or removes it.
    // A failure is thrown; nothing is retried.
    internal static async Task WriteRule(string token,string profile,ControlDRule rule,bool exists,bool remove,CancellationToken cancel)
    {
        if(!IdPattern.IsMatch(profile??"")||!ValidHost(rule.Host))throw new ControlDException("invalid","Unknown Control D profile or domain");
        if(remove){await Send(HttpMethod.Delete,new Uri(ApiBase,$"profiles/{profile}/rules/{Uri.EscapeDataString(rule.Host)}"),null,token,MaxJson,cancel);return;}
        var form=new List<KeyValuePair<string,string>>{new("do",rule.Do.ToString(CultureInfo.InvariantCulture)),new("status",rule.Status.ToString(CultureInfo.InvariantCulture)),
            new("hostnames[]",rule.Host),new("comment",rule.Comment??"")};
        if(rule.Group is {} group)form.Add(new("group",group.ToString(CultureInfo.InvariantCulture)));
        await Send(exists?HttpMethod.Put:HttpMethod.Post,new Uri(ApiBase,$"profiles/{profile}/rules"),new FormUrlEncodedContent(form),token,MaxJson,cancel);
    }

    static string Rfc3339(long seconds)=>DateTimeOffset.FromUnixTimeSeconds(seconds).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture);

    // CTRLD-03: one window of the activity log, [start, end] in Unix seconds. Full is true when
    // Control D returned its maximum, so the window holds more than was read.
    internal static async Task<(ControlDDecision[] Rows,bool Full)> Activity(string instance,string token,string endpoint,long start,long end,CancellationToken cancel)
    {
        if(!InstancePattern.IsMatch(instance??"")||!IdPattern.IsMatch(endpoint??""))throw new ControlDException("invalid","Unknown Control D region or endpoint");
        var query=$"v2/activity-log/csv?startTime={Uri.EscapeDataString(Rfc3339(start))}&endTime={Uri.EscapeDataString(Rfc3339(end))}&endpointId={Uri.EscapeDataString(endpoint)}";
        var bytes=await Get(new Uri(AnalyticsBase(instance),query),token,MaxCsv,cancel);
        return Parse(bytes,endpoint);
    }

    internal static (ControlDDecision[] Rows,bool Full) Parse(byte[] bytes,string endpoint)
    {
        var rows=new List<ControlDDecision>();
        try
        {
            using var reader=new StreamReader(new MemoryStream(bytes),new UTF8Encoding(false,true),detectEncodingFromByteOrderMarks:true);
            using var csv=new CsvReader(reader,new CsvConfiguration(CultureInfo.InvariantCulture){MissingFieldFound=null,BadDataFound=null});
            if(!csv.Read())return(Array.Empty<ControlDDecision>(),false);
            csv.ReadHeader();var header=csv.HeaderRecord??[];
            if(header.Length!=header.Distinct().Count()||!new[]{"timestamp","endpointId","question","action"}.All(header.Contains))
                throw new ControlDException("invalid","Control D's activity log has unexpected columns");
            string Field(string name)=>header.Contains(name)?csv.GetField(name)??"":"";
            while(csv.Read())
            {
                string stamp=Field("timestamp");
                if(!stamp.Contains('T')||!DateTimeOffset.TryParse(stamp,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var at)
                    ||!int.TryParse(Field("action"),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int action)||Field("question") is not {Length:>0} question)
                    throw new ControlDException("invalid","Control D's activity log has a row Pathweft cannot read");
                rows.Add(new(at.ToUnixTimeMilliseconds(),Field("endpointId") is {Length:>0} id?id:endpoint,question.TrimEnd('.').ToLowerInvariant(),Field("rrType"),action,
                    Field("trigger"),Field("triggerValue"),Field("answerCountryCode"),Field("answers"),Field("profileId")));
                if(rows.Count>Full)break;
            }
        }
        catch(Exception error)when(error is CsvHelperException or DecoderFallbackException or IOException)
        {throw new ControlDException("invalid","Control D's activity log could not be read");}
        return(rows.Take(Full).ToArray(),rows.Count>=Full);
    }
}

// CTRLD-03: the stored log. Windows record what was read (a gap is a one-second window that stayed
// full); pending holds the windows still to read, newest first.
internal sealed class ControlDStore:IDisposable
{
    internal static string FilePath=>Path.Combine(Settings.Dir,"controld.db");
    readonly SqliteConnection db;
    ControlDStore(SqliteConnection db){this.db=db;}
    public void Dispose()=>db.Dispose();

    internal static ControlDStore Open()
    {
        Directory.CreateDirectory(Settings.Dir);
        var store=new ControlDStore(ActivityRecorder.Open(FilePath,false));
        store.Execute("""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS decisions(at INTEGER NOT NULL,endpoint TEXT NOT NULL,domain TEXT NOT NULL,type TEXT,action INTEGER NOT NULL,trigger TEXT,value TEXT,country TEXT,answers TEXT,profile TEXT);
            CREATE INDEX IF NOT EXISTS decisions_endpoint_at ON decisions(endpoint,at);
            CREATE INDEX IF NOT EXISTS decisions_at ON decisions(at);
            CREATE TABLE IF NOT EXISTS windows(endpoint TEXT NOT NULL,start INTEGER NOT NULL,end INTEGER NOT NULL,read INTEGER NOT NULL,gap INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS windows_endpoint ON windows(endpoint,end);
            CREATE TABLE IF NOT EXISTS pending(endpoint TEXT NOT NULL,start INTEGER NOT NULL,end INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS status(key TEXT PRIMARY KEY,value TEXT);
            """);
        return store;
    }
    // Read-only views open the store only when it exists.
    internal static ControlDStore OpenExisting()=>File.Exists(FilePath)?Open():null;

    void Execute(string sql,params (string Name,object Value)[] values)
    {
        using var command=Command(sql,values);command.ExecuteNonQuery();
    }
    SqliteCommand Command(string sql,params (string Name,object Value)[] values)
    {
        var command=db.CreateCommand();command.CommandText=sql;
        foreach(var (name,value) in values)command.Parameters.AddWithValue(name,value??DBNull.Value);
        return command;
    }

    internal string Status(string key)
    {
        using var command=Command("SELECT value FROM status WHERE key=$k",("$k",key));
        return command.ExecuteScalar() as string;
    }
    internal void SetStatus(string key,string value)
    {
        if(value==null)Execute("DELETE FROM status WHERE key=$k",("$k",key));
        else Execute("INSERT INTO status(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value",("$k",key),("$v",value));
    }

    // Adds the parts of [from, to] not yet read or queued, newest first, in one-hour pieces. The last
    // two minutes of a window read close to its end are read again, since the log may still fill in.
    internal void Plan(string endpoint,long from,long to)
    {
        if(to-from<1)return;
        var covered=new List<(long Start,long End)>();
        using(var command=Command("SELECT start,end,read FROM windows WHERE endpoint=$e AND end>$f",("$e",endpoint),("$f",from)))
        using(var reader=command.ExecuteReader())
            while(reader.Read())
            {
                long start=reader.GetInt64(0),end=reader.GetInt64(1),read=reader.GetInt64(2);
                if(read-end<120)end=Math.Max(start,end-120);
                covered.Add((start,end));
            }
        using(var command=Command("SELECT start,end FROM pending WHERE endpoint=$e",("$e",endpoint)))
        using(var reader=command.ExecuteReader())
            while(reader.Read())covered.Add((reader.GetInt64(0),reader.GetInt64(1)));
        long cursor=to;
        foreach(var (start,end) in covered.Where(c=>c.End>from&&c.Start<to).OrderByDescending(c=>c.End).Append((from,from)))
        {
            if(end<cursor)
            {
                long top=cursor,bottom=Math.Max(from,end);
                while(top-bottom>=1)
                {
                    long piece=Math.Max(bottom,top-3600);
                    Execute("INSERT INTO pending(endpoint,start,end) VALUES($e,$s,$t)",("$e",endpoint),("$s",piece),("$t",top));
                    top=piece;
                }
            }
            cursor=Math.Min(cursor,start);
            if(cursor<=from)break;
        }
    }

    internal (long Id,string Endpoint,long Start,long End)? NextPending()
    {
        using var command=Command("SELECT rowid,endpoint,start,end FROM pending ORDER BY end DESC,start DESC LIMIT 1");
        using var reader=command.ExecuteReader();
        return reader.Read()?(reader.GetInt64(0),reader.GetString(1),reader.GetInt64(2),reader.GetInt64(3)):null;
    }

    internal void Split((long Id,string Endpoint,long Start,long End) job,long middle)
    {
        using var transaction=db.BeginTransaction();
        Execute("DELETE FROM pending WHERE rowid=$id",("$id",job.Id));
        Execute("INSERT INTO pending(endpoint,start,end) VALUES($e,$s,$t),($e,$m,$u)",("$e",job.Endpoint),("$s",job.Start),("$t",middle),("$m",middle),("$u",job.End));
        transaction.Commit();
    }

    // A window read in full replaces what was stored for [start, end); a row at the end second belongs
    // to the next window, so windows that touch never store a decision twice.
    internal int Save((long Id,string Endpoint,long Start,long End) job,ControlDDecision[] rows,bool gap,long readAt)
    {
        long from=job.Start*1000,to=job.End*1000;int added=0;
        using var transaction=db.BeginTransaction();
        Execute("DELETE FROM decisions WHERE endpoint=$e AND at>=$f AND at<$t",("$e",job.Endpoint),("$f",from),("$t",to));
        using(var insert=Command("INSERT INTO decisions(at,endpoint,domain,type,action,trigger,value,country,answers,profile) VALUES($at,$e,$d,$ty,$a,$tr,$v,$c,$an,$p)"))
        {
            var p=new[]{"$at","$e","$d","$ty","$a","$tr","$v","$c","$an","$p"}.Select(name=>{var parameter=insert.CreateParameter();parameter.ParameterName=name;insert.Parameters.Add(parameter);return parameter;}).ToArray();
            insert.Prepare();
            foreach(var row in rows.Where(r=>r.At>=from&&r.At<to))
            {
                object[] values=[row.At,job.Endpoint,row.Domain,row.Type,row.Action,row.Trigger,row.Value,row.Country,row.Answers,row.Profile];
                for(int i=0;i<p.Length;i++)p[i].Value=values[i]??DBNull.Value;
                insert.ExecuteNonQuery();added++;
            }
        }
        Execute("INSERT INTO windows(endpoint,start,end,read,gap) VALUES($e,$s,$t,$r,$g)",("$e",job.Endpoint),("$s",job.Start),("$t",job.End),("$r",readAt),("$g",gap?1:0));
        Execute("DELETE FROM pending WHERE rowid=$id",("$id",job.Id));
        transaction.Commit();
        return added;
    }

    // Decisions and windows older than the kept days go; queued windows outside an endpoint's range
    // or of an endpoint no longer listed go too.
    internal void Prune(long keptFrom,IReadOnlyDictionary<string,long> horizons)
    {
        Execute("DELETE FROM decisions WHERE at<$f",("$f",keptFrom*1000));
        Execute("DELETE FROM windows WHERE end<$f",("$f",keptFrom));
        using var command=Command("SELECT rowid,endpoint,end FROM pending");
        var drop=new List<long>();
        using(var reader=command.ExecuteReader())
            while(reader.Read())
                if(!horizons.TryGetValue(reader.GetString(1),out long from)||reader.GetInt64(2)<=from)drop.Add(reader.GetInt64(0));
        foreach(long id in drop)Execute("DELETE FROM pending WHERE rowid=$id",("$id",id));
    }

    internal int PendingCount()
    {
        using var command=Command("SELECT count(*) FROM pending");
        return Convert.ToInt32(command.ExecuteScalar(),CultureInfo.InvariantCulture);
    }

    // Windows still to read that end after the given time (Unix seconds): the widget is catching up.
    internal int PendingSince(long from)
    {
        using var command=Command("SELECT count(*) FROM pending WHERE end>$from",("$from",from));
        return Convert.ToInt32(command.ExecuteScalar(),CultureInfo.InvariantCulture);
    }

    // ---- Views (CTRLD-02, CTRLD-04) ----
    static string Where(string endpoint)=>endpoint==null?"at>=$f AND at<$t":"endpoint=$e AND at>=$f AND at<$t";

    internal ControlDDecision[] Decisions(string endpoint,long fromMs,long toMs,int limit)
    {
        using var command=Command($"SELECT at,endpoint,domain,type,action,trigger,value,country,answers,profile FROM decisions WHERE {Where(endpoint)} ORDER BY at DESC LIMIT $l",
            ("$e",endpoint),("$f",fromMs),("$t",toMs),("$l",limit));
        using var reader=command.ExecuteReader();var rows=new List<ControlDDecision>();
        string Text(int i)=>reader.IsDBNull(i)?"":reader.GetString(i);
        while(reader.Read())rows.Add(new(reader.GetInt64(0),reader.GetString(1),reader.GetString(2),Text(3),reader.GetInt32(4),Text(5),Text(6),Text(7),Text(8),Text(9)));
        return rows.ToArray();
    }

    // MCP-10: decisions for the MCP tools, newest first, filtered by domain (with its subdomains) and class, paged with the total.
    static string Filter(string endpoint,string domain,int? decision)=>Where(endpoint)
        +(domain==null?"":" AND (domain=$d OR domain LIKE $s ESCAPE '\\')")
        +(decision switch{0=>" AND action=0",1=>" AND action=1",2=>" AND action IN (2,3)",3=>" AND action NOT IN (0,1,2,3)",_=>""});
    static (string,object)[] FilterValues(string endpoint,long fromMs,long toMs,string domain)=>
        [("$e",endpoint),("$f",fromMs),("$t",toMs),("$d",domain),("$s",domain==null?null:"%."+domain.Replace("\\","\\\\").Replace("%","\\%").Replace("_","\\_"))];
    internal (ControlDDecision[] Rows,int Total) Page(string endpoint,long fromMs,long toMs,string domain,int? decision,int offset,int limit)
    {
        string where=Filter(endpoint,domain,decision);var values=FilterValues(endpoint,fromMs,toMs,domain);
        int total;
        using(var count=Command($"SELECT count(*) FROM decisions WHERE {where}",values))total=Convert.ToInt32(count.ExecuteScalar(),CultureInfo.InvariantCulture);
        using var command=Command($"SELECT at,endpoint,domain,type,action,trigger,value,country,answers,profile FROM decisions WHERE {where} ORDER BY at DESC LIMIT $l OFFSET $o",
            [..values,("$l",limit),("$o",offset)]);
        using var reader=command.ExecuteReader();var rows=new List<ControlDDecision>();
        string Text(int i)=>reader.IsDBNull(i)?"":reader.GetString(i);
        while(reader.Read())rows.Add(new(reader.GetInt64(0),reader.GetString(1),reader.GetString(2),Text(3),reader.GetInt32(4),Text(5),Text(6),Text(7),Text(8),Text(9)));
        return(rows.ToArray(),total);
    }
    // DL-32: the newest decision about one name, its subdomains left out.
    internal ControlDDecision Newest(string endpoint,long fromMs,long toMs,string domain)
    {
        using var command=Command($"SELECT at,endpoint,type,action,trigger,value FROM decisions WHERE {Where(endpoint)} AND domain=$d ORDER BY at DESC LIMIT 1",
            ("$e",endpoint),("$f",fromMs),("$t",toMs),("$d",domain));
        using var reader=command.ExecuteReader();
        string Text(int i)=>reader.IsDBNull(i)?"":reader.GetString(i);
        return reader.Read()?new(reader.GetInt64(0),reader.GetString(1),domain,Text(2),reader.GetInt32(3),Text(4),Text(5),"","",""):null;
    }
    // MCP-10: the domains asked most often in one decision class.
    internal (string Domain,int Count)[] TopDomains(string endpoint,long fromMs,long toMs,int decision,int limit)
    {
        using var command=Command($"SELECT domain,count(*) AS n FROM decisions WHERE {Filter(endpoint,null,decision)} GROUP BY domain ORDER BY n DESC,domain LIMIT $l",
            [..FilterValues(endpoint,fromMs,toMs,null),("$l",limit)]);
        using var reader=command.ExecuteReader();var rows=new List<(string,int)>();
        while(reader.Read())rows.Add((reader.GetString(0),reader.GetInt32(1)));
        return rows.ToArray();
    }
    internal (long From,long To)? Span()
    {
        using var command=Command("SELECT min(at),max(at) FROM decisions");
        using var reader=command.ExecuteReader();
        return reader.Read()&&!reader.IsDBNull(0)?(reader.GetInt64(0),reader.GetInt64(1)):null;
    }

    // Counts per decision class: 0 blocked, 1 allowed, 2 redirected, 3 failed.
    internal static int Class(int action)=>action switch{0=>0,1=>1,2 or 3=>2,_=>3};
    internal int[] Counts(string endpoint,long fromMs,long toMs)
    {
        var counts=new int[4];
        using var command=Command($"SELECT action,count(*) FROM decisions WHERE {Where(endpoint)} GROUP BY action",("$e",endpoint),("$f",fromMs),("$t",toMs));
        using var reader=command.ExecuteReader();
        while(reader.Read())counts[Class(reader.GetInt32(0))]+=reader.GetInt32(1);
        return counts;
    }

    // CTRLD-11: decisions per class in `slots` equal parts of the range, counted in the store.
    internal int[,] Buckets(string endpoint,long fromMs,long toMs,int slots)
    {
        var counts=new int[slots,4];if(toMs<=fromMs)return counts;
        using var command=Command($"SELECT (at-$f)*$n/($t-$f) AS slot,action,count(*) FROM decisions WHERE {Where(endpoint)} GROUP BY slot,action",
            ("$e",endpoint),("$f",fromMs),("$t",toMs),("$n",(long)slots));
        using var reader=command.ExecuteReader();
        while(reader.Read())counts[Math.Clamp((int)reader.GetInt64(0),0,slots-1),Class(reader.GetInt32(1))]+=reader.GetInt32(2);
        return counts;
    }

    internal (long Start,long End)[] Gaps(string endpoint,long from,long to)
    {
        using var command=Command(endpoint==null?"SELECT start,end FROM windows WHERE gap=1 AND end>$f AND start<$t ORDER BY start DESC":"SELECT start,end FROM windows WHERE gap=1 AND endpoint=$e AND end>$f AND start<$t ORDER BY start DESC",
            ("$e",endpoint),("$f",from),("$t",to));
        using var reader=command.ExecuteReader();var gaps=new List<(long,long)>();
        while(reader.Read())gaps.Add((reader.GetInt64(0),reader.GetInt64(1)));
        return gaps.ToArray();
    }
}

// CTRLD-03: the background collection, every 60 seconds while Control D is on and a token is saved.
internal static class ControlDCollector
{
    internal const int RoundRequests=16;
    internal static Func<DateTimeOffset> Now=()=>DateTimeOffset.UtcNow;
    // Raised (on a worker thread) after a round stored decisions or changed the collection's state.
    internal static event Action Changed;
    // Verification runs rounds itself and keeps the timer off.
    internal static bool Manual;
    static readonly object sync=new();
    static readonly SemaphoreSlim rounds=new(1,1);
    static CancellationTokenSource running;

    internal static void Apply()
    {
        lock(sync)
        {
            // A change (a saved token, Check, another endpoint) reads at once instead of waiting for the next minute.
            if(Settings.ControlD&&!Manual){if(running==null){running=new();var token=running.Token;_=Task.Run(()=>Loop(token));}else{var token=running.Token;_=Task.Run(()=>Once(token));}}
            else{running?.Cancel();running=null;}
        }
        Changed?.Invoke();
    }

    static async Task Loop(CancellationToken cancel)
    {
        try
        {
            using var timer=new PeriodicTimer(TimeSpan.FromSeconds(60));
            do await Once(cancel);
            while(await timer.WaitForNextTickAsync(cancel));
        }
        catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
    }

    // One round whose unexpected failure is shown and leaves the minute timer running.
    static async Task Once(CancellationToken cancel)
    {
        try{await RoundAsync(cancel);}
        catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
        catch(Exception error)
        {
            try{using var store=ControlDStore.Open();store.SetStatus("error","Control D could not be read: "+error.Message);store.SetStatus("error.at",Now().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));}
            catch(Exception again)when(again is SqliteException or IOException or UnauthorizedAccessException){}
            Changed?.Invoke();
        }
    }

    // The account (instance and endpoints) is read again every hour or after Check in Settings.
    internal static ControlDAccount CachedAccount()
    {
        try
        {
            using var store=ControlDStore.OpenExisting();
            return store?.Status("account") is {} json?JsonSerializer.Deserialize<ControlDAccount>(json):null;
        }
        catch(Exception error)when(error is SqliteException or IOException or JsonException){return null;}
    }
    internal static void StoreAccount(ControlDAccount account)
    {
        using var store=ControlDStore.Open();
        store.SetStatus("account",JsonSerializer.Serialize(account));
        store.SetStatus("account.read",Now().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        // PC-26: only auto-assign the endpoint when there is exactly one; never silently pick the first of several.
        if(account.Endpoints.Length==1&&Settings.ControlDEndpoint!=account.Endpoints[0].Id){Settings.ControlDEndpoint=account.Endpoints[0].Id;Settings.Save();}
    }

    // PC-26: confirm this PC's endpoint only when saved and still present, or when the account has a single endpoint.
    internal static string MainEndpoint(ControlDAccount account)=>
        account?.Endpoints.FirstOrDefault(e=>e.Id==Settings.ControlDEndpoint)?.Id
        ??(account?.Endpoints.Length==1?account.Endpoints[0].Id:null);

    // One round: plan what is missing, then read at most 16 windows, newest first. Returns the number
    // of log requests made. A failure ends the round; the next round waits for any retry time.
    internal static async Task<int> RoundAsync(CancellationToken cancel)
    {
        await rounds.WaitAsync(cancel);
        int requests=0;bool changed=false;
        try
        {
            var now=Now();long nowSeconds=now.ToUnixTimeSeconds();
            using var store=ControlDStore.Open();
            if(long.TryParse(store.Status("retry"),out long retry)&&retry>nowSeconds)return 0;
            try
            {
                var token=ControlDApi.Token()??throw new ControlDException("no-token","No Control D token is saved");
                var account=store.Status("account") is {} json?JsonSerializer.Deserialize<ControlDAccount>(json):null;
                if(account==null||!long.TryParse(store.Status("account.read"),out long read)||nowSeconds-read>=3600)
                {
                    account=await ControlDApi.Account(token,cancel);
                    store.SetStatus("account",JsonSerializer.Serialize(account));store.SetStatus("account.read",nowSeconds.ToString(CultureInfo.InvariantCulture));
                }
                long earliest=now.AddMonths(-1).AddMinutes(5).ToUnixTimeSeconds();
                long kept=Math.Max(earliest,nowSeconds-Settings.ControlDDays*86400L);
                // CTRLD-10: every endpoint over the kept days, so the tab's All devices view has them all.
                var horizons=account.Endpoints.ToDictionary(e=>e.Id,_=>kept);
                store.Prune(kept,horizons);
                foreach(var (endpoint,from) in horizons)store.Plan(endpoint,from,nowSeconds);
                while(requests<RoundRequests&&store.NextPending() is {} job)
                {
                    requests++;
                    var (rows,full)=await ControlDApi.Activity(account.Instance,token,job.Endpoint,job.Start,job.End,cancel);
                    if(full&&job.End-job.Start>1){store.Split(job,job.Start+(job.End-job.Start)/2);continue;}
                    if(store.Save(job,rows,full,nowSeconds)>0||full)changed=true;
                }
                store.SetStatus("collected",nowSeconds.ToString(CultureInfo.InvariantCulture));
                if(store.Status("error")!=null){store.SetStatus("error",null);changed=true;}
                store.SetStatus("retry",null);
            }
            catch(ControlDException error)
            {
                store.SetStatus("error",error.Message);store.SetStatus("error.at",nowSeconds.ToString(CultureInfo.InvariantCulture));
                store.SetStatus("retry",error.RetryAfter is {} wait?(nowSeconds+(long)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture):null);
                changed=true;
            }
        }
        catch(Exception error)when(error is SqliteException or IOException or UnauthorizedAccessException or JsonException){changed=true;}
        finally{rounds.Release();}
        if(changed||requests>0)Changed?.Invoke();
        return requests;
    }

    // What the status line shows: the last collection, a failure and when it retries.
    internal static (DateTimeOffset? Collected,string Error,DateTimeOffset? Retry,int Pending) State()
    {
        try
        {
            using var store=ControlDStore.OpenExisting();
            if(store==null)return(null,null,null,0);
            DateTimeOffset? At(string key)=>long.TryParse(store.Status(key),out long s)?DateTimeOffset.FromUnixTimeSeconds(s):null;
            return(At("collected"),store.Status("error"),At("retry"),store.PendingCount());
        }
        catch(Exception error)when(error is SqliteException or IOException){return(null,error.Message,null,0);}
    }
}
