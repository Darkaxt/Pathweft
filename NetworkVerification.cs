#if DEBUG
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FileExplorer;

// NET-10 verification (specialist scenario "network"): the Network card and view
// against a fake NET-07 pipe that answers with fixed data, then with no service.
public partial class MainWindow
{
    internal async Task VerifyNetwork106(string root,Action<bool,string> check)
    {
        performance.AutomaticIo=false;Settings.Stats=2;ApplyStats();SetSinglePane(true);SetActive(Left);
        await S1Verification.Navigate(Left,root);
        async Task Settle()=>await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);
        var fake=new FakeNetworkService("Pathweft.Network.Verify."+Guid.NewGuid().ToString("N"));
        using var stop=new CancellationTokenSource();
        var serving=fake.Serve(stop.Token);
        using var client=new NetworkClient(fake.Name);
        performance.UseNetworkClientForVerification(client);
        PerformanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
        await performance.NetworkPollNowForVerification();await Settle();
        check(performance.NetworkCardForVerification.StartsWith("1.5 KB/s"),"NET-10 card: live rate of all apps without tunnel overhead: "+performance.NetworkCardForVerification);
        check(performance.NetworkCardForVerification.Contains("↓")&&performance.NetworkCardForVerification.Contains("↑"),"NET-10 card shows download and upload");
        performance.Select(PerformancePanel.Network);await performance.NetworkLoadForVerification;await Settle();
        check(performance.Analysis.Child is Grid&&performance.Analysis.Visibility==Visibility.Visible,"NET-10 the Network card opens its own view in the analysis area");
        var live=performance.NetworkAppsForVerification;
        check(live.Length==2&&live[0].Name=="The curl executable"&&live[0].DownText.EndsWith("/s"),"NET-10 live per-app rates: "+string.Join("; ",live.Select(r=>r.Name+" "+r.DownText+" "+r.UpText)));
        performance.NetworkRangeForVerification(1);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        var apps=performance.NetworkAppsForVerification;
        check(apps.Length==3&&apps[0].Name=="The curl executable"&&apps[0].In==20_037_999&&apps[0].Out==5_008_208,"NET-10 per-app totals for the range: "+string.Join("; ",apps.Select(r=>r.Name+" "+r.In+"/"+r.Out)));
        check(apps.Any(r=>r.Name=="Windows PowerShell 5.1"&&r.Local==12_000_000&&r.In==0),"NET-10 loopback-only app shows its Local traffic");
        string split=performance.NetworkSplitForVerification;
        check(split.Contains("Internet ↓ 20 MB")&&split.Contains("LAN")&&split.Contains("Tailscale")&&split.Contains("Local ↓ 6 MB"),"NET-10 Internet/LAN/Tailscale/Local split: "+split);
        var buckets=performance.NetworkChartForVerification.Points;
        check(buckets.Length is >= 60 and <= 61,"NET-10 graph has one bucket per minute of the hour: "+buckets.Length);
        check(buckets.Count(b=>b.In==null)>=4&&buckets.Any(b=>b.In==1000)&&buckets.Any(b=>b.In==0),"NET-10 gaps stay blank while quiet minutes are zero: nulls "+buckets.Count(b=>b.In==null));
        check(performance.NetworkStatusForVerification.Contains("service stopped"),"NET-10 status names the recorded gap: "+performance.NetworkStatusForVerification);
        int before=fake.Requests.Count;
        performance.NetworkAppForVerification(0);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        var asked=fake.Requests.Skip(before).ToArray();
        check(asked.Any(r=>r.Contains("\"op\":\"hosts\"")&&r.Contains("\"app\":24"))&&asked.Any(r=>r.Contains("\"op\":\"series\"")&&r.Contains("\"app\":24")),"NET-10 selecting an app drills down to its hosts and history");
        var hosts=performance.NetworkHostsForVerification;
        check(hosts.Length==1&&hosts[0].Host=="speed.cloudflare.com"&&hosts[0].Scope=="internet"&&hosts[0].Ports=="443","NET-10 host rows: name, address, scope, ports");
        stop.Cancel();await serving;
        using(var absent=new NetworkClient("Pathweft.Network.Absent."+Guid.NewGuid().ToString("N")))
        {
            performance.UseNetworkClientForVerification(absent);
            performance.NetworkRangeForVerification(2);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
            check(performance.NetworkStatusForVerification.Contains("not running"),"NET-10 an absent service is stated: "+performance.NetworkStatusForVerification);
            await performance.NetworkPollNowForVerification();await Settle();
            check(performance.NetworkCardForVerification.StartsWith("—"),"NET-10 card shows no rate without the service: "+performance.NetworkCardForVerification);
            performance.Select(PerformancePanel.Cpu);await Settle();
            check(performance.Analysis.Child is ScrollViewer,"NET-10 other cards get the analysis view back");
            performance.Select(-1);await Settle();
            performance.UseNetworkClientForVerification(NetworkClient.Shared);
        }
        await VerifyNetworkDigest111(check);
        await VerifyNetworkMcp112(check);
        VerifyNetworkHelp113(check);
    }

    // NET-13: Help describes the Network view, what is measured, the no-blocking default and where data is kept.
    static void VerifyNetworkHelp113(Action<bool,string> check)
    {
        string view=HelpWindow.TextForVerification("Network")??"",none=HelpWindow.TextForVerification("Nothing is blocked")??"",apps=HelpWindow.TextForVerification("New apps")??"";
        check(view.Contains("Network view")&&view.Contains("Internet, LAN, Tailscale and Local")&&view.Contains("no driver")&&view.Contains(@"C:\ProgramData\Pathweft\services\network")&&view.Contains("14 days"),"NET-13 Help: the Network view, what is measured and where data is kept");
        check(none.Contains("never blocks")&&apps.Contains("Mute")&&apps.Contains("Snooze 7 days"),"NET-13 Help: nothing is blocked; new apps, mute and snooze");
        check((HelpWindow.TextForVerification("Agents (MCP)")??"").Contains("network usage"),"NET-13 Help: the MCP reads network usage");
    }

    // NET-12: get_network_usage and get_network_connections on the --performance-mcp server, through the pipe.
    static async Task VerifyNetworkMcp112(Action<bool,string> check)
    {
        var fake=new FakeNetworkService("Pathweft.Network.Verify."+Guid.NewGuid().ToString("N"));
        fake.Apps.Add(new{id=24,key="signed:curl",kind="app",name="The curl executable",path=@"C:\Windows\System32\curl.exe",publisher="Microsoft Windows",signed=true});
        using var stop=new CancellationTokenSource();
        var serving=fake.Serve(stop.Token);
        string profile=Path.Combine(Settings.Dir,"mcp-network");Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile,"settings.txt"),"performance.record=0\n");
        async Task Session(string pipe,Func<Func<string,object,Task<JsonElement>>,Task> body)
        {
            var start=new ProcessStartInfo(Program.Executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            start.ArgumentList.Add("--performance-mcp");start.Environment["PATHWEFT_PROFILE"]=profile;start.Environment["PATHWEFT_VERIFY_NETWORK_PIPE"]=pipe;
            using var child=Process.Start(start);var errors=child.StandardError.ReadToEndAsync();int id=0;
            async Task<JsonElement> Call(string method,object parameters)
            {
                await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=++id,method,@params=parameters}));await child.StandardInput.FlushAsync();
                using var response=JsonDocument.Parse(await child.StandardOutput.ReadLineAsync()??"{}");return response.RootElement.Clone();
            }
            await Call("initialize",new{protocolVersion="2025-06-18",capabilities=new{},clientInfo=new{name="Pathweft NET-12 check",version="1"}});
            await child.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");await child.StandardInput.FlushAsync();
            await body(Call);
            child.StandardInput.Close();await child.WaitForExitAsync();
            check(child.ExitCode==0&&(await errors).Length==0,"NET-12 MCP server exits cleanly");
        }
        static (bool Error,JsonElement Data,string Text) Result(JsonElement reply)
        {
            var result=reply.GetProperty("result");string text=result.GetProperty("content")[0].GetProperty("text").GetString();
            bool error=result.GetProperty("isError").GetBoolean();
            return(error,error?default:JsonDocument.Parse(text).RootElement.Clone(),text);
        }
        try
        {
            await Session(fake.Name,async call=>
            {
                var tools=(await call("tools/list",new{})).GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
                var usageTool=tools.FirstOrDefault(t=>t.GetProperty("name").GetString()=="get_network_usage");
                var rowsTool=tools.FirstOrDefault(t=>t.GetProperty("name").GetString()=="get_network_connections");
                check(usageTool.ValueKind==JsonValueKind.Object&&rowsTool.ValueKind==JsonValueKind.Object&&usageTool.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()
                    &&rowsTool.GetProperty("inputSchema").GetProperty("properties").TryGetProperty("iface",out _),"NET-12 both network tools are listed, read-only, with their filters");
                var usage=Result(await call("tools/call",new{name="get_network_usage",arguments=new{last_minutes=60,limit=2}}));
                check(!usage.Error&&usage.Data.GetProperty("total").GetInt32()==3&&usage.Data.GetProperty("returned").GetInt32()==2&&usage.Data.GetProperty("next_offset").GetInt32()==2
                    &&usage.Data.GetProperty("rows")[0].GetProperty("in").GetInt64()==20_037_999&&usage.Data.GetProperty("tier").GetString()=="minute","NET-12 get_network_usage: per-app totals, paged: "+usage.Text[..Math.Min(300,usage.Text.Length)]);
                int before=fake.Requests.Count;
                var rows=Result(await call("tools/call",new{name="get_network_connections",arguments=new{app=24,port=443,iface="physical",limit=2}}));
                var asked=fake.Requests.Skip(before).FirstOrDefault(r=>r.Contains("\"op\":\"rows_range\""))??"";
                check(!rows.Error&&rows.Data.GetProperty("returned").GetInt32()==2&&rows.Data.GetProperty("has_more").GetBoolean()&&rows.Data.GetProperty("next_after").GetInt64()==2
                    &&rows.Data.GetProperty("rows")[0].GetProperty("app_name").GetString()=="The curl executable"&&rows.Data.GetProperty("rows")[0].GetProperty("dns").GetString()=="speed.cloudflare.com",
                    "NET-12 get_network_connections: rows with app names and a continuation: "+rows.Text[..Math.Min(300,rows.Text.Length)]);
                check(asked.Contains("\"app\":24")&&asked.Contains("\"port\":443")&&asked.Contains("\"iface\":\"physical\"")&&asked.Contains("\"limit\":2"),"NET-12 filters reach the service: "+asked);
                var badIface=Result(await call("tools/call",new{name="get_network_connections",arguments=new{iface="wifi"}}));
                var badIp=Result(await call("tools/call",new{name="get_network_connections",arguments=new{ip="not-an-ip"}}));
                var badArg=await call("tools/call",new{name="get_network_usage",arguments=new{delete=true}});
                var tooLong=Result(await call("tools/call",new{name="get_network_usage",arguments=new{from="2024-01-01T00:00:00Z",to="2026-01-01T00:00:00Z"}}));
                check(badIface.Error&&badIp.Error&&tooLong.Error&&(badArg.TryGetProperty("error",out _)||badArg.GetProperty("result").GetProperty("isError").GetBoolean()),"NET-12 invalid interface, address, unknown argument and a range over 366 days are refused");
            });
            await Session("Pathweft.Network.Absent."+Guid.NewGuid().ToString("N"),async call=>
            {
                var absent=Result(await call("tools/call",new{name="get_network_usage",arguments=new{}}));
                check(absent.Error&&absent.Text.Contains("not running"),"NET-12 an absent service is a stated error: "+absent.Text);
            });
        }
        finally{stop.Cancel();await serving;}
    }

    // NET-11: new identities grouped, notifications only for notable ones, mute and snooze per program path.
    async Task VerifyNetworkDigest111(Action<bool,string> check)
    {
        check(NetworkDigest.BuildOrScratch(@"D:\Projects\x\target\release\tool.exe")&&NetworkDigest.BuildOrScratch(@"D:\a\obj\Debug\x.exe")&&NetworkDigest.BuildOrScratch(@"C:\Users\u\AppData\Local\Temp\setup.exe")
            &&!NetworkDigest.BuildOrScratch(@"C:\Program Files\App\app.exe")&&!NetworkDigest.BuildOrScratch(@"C:\Tools\build.exe"),"NET-11 build and scratch origins: target, obj and temp folders; not Program Files or a file named build.exe");
        var fake=new FakeNetworkService("Pathweft.Network.Verify."+Guid.NewGuid().ToString("N"));
        using var stop=new CancellationTokenSource();
        var serving=fake.Serve(stop.Token);
        using var client=new NetworkClient(fake.Name);
        performance.StopNetworkDigestForVerification();
        File.Delete(Path.Combine(Settings.Dir,"network-digest.json"));performance.ResetNetworkDigestForVerification();
        performance.UseNetworkClientForVerification(client);
        var notices=new List<string>();void Notice(string text)=>notices.Add(text);
        performance.NetworkNotice+=Notice;
        try
        {
            var now=DateTimeOffset.UtcNow;
            void App(long id,string kind,string name,string path,string publisher,double daysAgo)=>fake.Apps.Add(new{id,key=(publisher!=null?"signed:"+publisher+"|"+name:"path:"+(path??name)).ToLowerInvariant(),kind,name,path,publisher,signed=publisher!=null,
                first_seen=now.AddDays(-daysAgo).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),last_seen=now.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")});
            App(1,"app","Windows PowerShell",@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe","Microsoft Windows",10);
            App(2,"app","tool.exe",@"D:\Projects\x\target\release\tool.exe",null,1);
            App(3,"app","VLC media player",@"C:\Program Files\VideoLAN\VLC\vlc.exe","VideoLAN",1);
            App(4,"service","Service: Dnscache",null,null,1);
            App(5,"system","System (SMB, kernel)",null,null,1);
            await performance.NetworkDigestCheckNowForVerification();
            var digest=performance.NetworkDigestForVerification;
            check(notices.Count==0&&digest.Length==3&&digest.All(i=>i.Reason==null),"NET-11 the first check is a baseline: new identities listed, none announced: "+string.Join("; ",digest.Select(i=>i.App.Name+" > "+i.Group)));
            check(digest.Any(i=>i.App.Id==2&&i.Group==NetworkDigest.BuildGroup)&&digest.Any(i=>i.App.Id==3&&i.Group=="VideoLAN")&&digest.Any(i=>i.App.Id==4&&i.Group==NetworkDigest.ServiceGroup)&&!digest.Any(i=>i.App.Id==1),
                "NET-11 build programs grouped, signed apps by publisher, services together; older apps not in the 7-day digest");
            App(6,"app","odd.exe",@"C:\Users\u\Downloads\odd.exe",null,0);
            App(7,"app","vlc.exe",@"C:\Program Files\VideoLAN\VLC\vlc.exe",null,0);
            await performance.NetworkDigestCheckNowForVerification();
            digest=performance.NetworkDigestForVerification;
            check(notices.Count==1&&notices[0].Contains("2 programs")&&notices[0].Contains("Nothing was blocked"),"NET-11 one notification for the notable new programs: "+string.Join(" | ",notices));
            check(digest.Any(i=>i.App.Id==6&&i.Reason!=null&&i.Reason.StartsWith("Unsigned"))&&digest.Any(i=>i.App.Id==7&&i.Reason=="Publisher changed: was VideoLAN, now unsigned"),"NET-11 notable: unsigned outside build folders, and a changed publisher at a known path");
            check(performance.NetworkDigestHeaderForVerification.Contains("2 to review"),"NET-11 the Network view lists them: "+performance.NetworkDigestHeaderForVerification);
            performance.NetworkMuteForVerification(@"c:\users\u\downloads\odd.exe",true);
            performance.NetworkSnoozeForVerification(@"c:\program files\videolan\vlc\vlc.exe");
            App(8,"app","Odd tool",@"C:\Users\u\Downloads\odd.exe","Odd Corp",0);
            App(9,"app","VLC",@"C:\Program Files\VideoLAN\VLC\vlc.exe","Someone Else",0);
            App(10,"app","setup.exe",@"C:\Users\u\AppData\Local\Temp\setup.exe",null,0);
            await performance.NetworkDigestCheckNowForVerification();
            check(notices.Count==1,"NET-11 a muted path, a snoozed path and a temp-folder program raise no notification: "+string.Join(" | ",notices));
            App(11,"app","new.exe",@"C:\Tools\new.exe",null,0);
            await performance.NetworkDigestCheckNowForVerification();
            check(notices.Count==2&&notices[1].Contains("new.exe"),"NET-11 the next notable program is announced by name: "+notices.LastOrDefault());
            var saved=JsonDocument.Parse(File.ReadAllText(Path.Combine(Settings.Dir,"network-digest.json"))).RootElement;
            check(saved.GetProperty("After").GetInt64()==11&&saved.GetProperty("Muted").EnumerateArray().Any(m=>m.GetString()==@"c:\users\u\downloads\odd.exe")&&saved.GetProperty("Snoozed").EnumerateObject().Any(),"NET-11 last reviewed identity, mute and snooze kept in the profile");
            performance.NetworkMuteForVerification(@"c:\users\u\downloads\odd.exe",false);
            check(!JsonDocument.Parse(File.ReadAllText(Path.Combine(Settings.Dir,"network-digest.json"))).RootElement.GetProperty("Muted").EnumerateArray().Any(),"NET-11 unmute");
        }
        finally
        {
            performance.NetworkNotice-=Notice;
            stop.Cancel();await serving;
            performance.UseNetworkClientForVerification(NetworkClient.Shared);
        }
    }
}

internal sealed partial class PerformancePanel
{
    internal void UseNetworkClientForVerification(NetworkClient client){networkClient=client;networkRate=null;networkHistory.Clear();}
    internal void StopNetworkDigestForVerification(){AutomaticNetworkDigest=false;networkDigestTimer.Stop();}
}

// Answers NET-07 requests with fixed data shaped like console run 3.
internal sealed class FakeNetworkService(string name)
{
    internal string Name=>name;
    internal readonly ConcurrentQueue<string> Requests=new();
    internal readonly List<object> Apps=new();
    internal async Task Serve(CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            var server=new NamedPipeServerStream(name,PipeDirection.InOut,4,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
            try{await server.WaitForConnectionAsync(token);}
            catch(OperationCanceledException){server.Dispose();return;}
            _=Task.Run(async()=>
            {
                using(server)
                using(var reader=new StreamReader(server,new UTF8Encoding(false),false,1<<16,true))
                {
                    try
                    {
                        while(await reader.ReadLineAsync(token) is {} line)
                        {
                            Requests.Enqueue(line);
                            var bytes=Encoding.UTF8.GetBytes(Answer(JsonNode.Parse(line)!.AsObject())+"\n");
                            await server.WriteAsync(bytes,token);await server.FlushAsync(token);
                        }
                    }
                    catch(Exception error)when(error is IOException or OperationCanceledException){}
                }
            });
        }
    }
    static string Minute(DateTimeOffset t)=>new DateTimeOffset(t.UtcTicks-t.UtcTicks%TimeSpan.TicksPerMinute,TimeSpan.Zero).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
    string Answer(JsonObject request)
    {
        string op=(string)request["op"];long? app=request["app"]?.GetValue<long>();
        var now=DateTimeOffset.UtcNow;
        object answer=op switch
        {
            "live"=>new{v=1,ok=true,window=10,latest=Minute(now),lag_s=1,apps=new object[]{
                new{app=24,name="The curl executable",kind="app",@in=10000,@out=5000,in_per_s=1000.0,out_per_s=500.0},
                new{app=9,name="Tailscale tunnel overhead",kind="tunnel",@in=2000,@out=0,in_per_s=200.0,out_per_s=0.0}}},
            "usage"=>new{v=1,ok=true,tier="minute",apps=new object[]{
                new{app=24,name="The curl executable",kind="app",@in=20_037_999,@out=5_008_208,by_iface=new{physical=new{@in=20_037_999,@out=5_008_208}}},
                new{app=9,name="Tailscale tunnel overhead",kind="tunnel",@in=69_088,@out=21_520,by_iface=new{physical=new{@in=69_088,@out=21_520}}},
                new{app=7,name="Windows PowerShell 5.1",kind="app",@in=0,@out=0,by_iface=new{loopback=new{@in=6_000_000,@out=6_000_000}}}},
                totals=new{loopback=new{@in=6_000_000,@out=6_000_000}},gaps=Array.Empty<object>()},
            "series"=>new{v=1,ok=true,tier="minute",app,coverage_from=Minute(now.AddHours(-2)),
                points=Enumerable.Range(0,10).Select(i=>new object[]{Minute(now.AddMinutes(-30+i)),1000L,100L}).ToArray(),
                gaps=new[]{new[]{Minute(now.AddMinutes(-15)),Minute(now.AddMinutes(-10)),"service_stopped"}}},
            "hosts"=>new{v=1,ok=true,source="fine",app,
                hosts=app==24?new object[]{new{ip="2001:db8::da",name="speed.cloudflare.com",scope="internet",@in=20_037_999,@out=5_008_208,ports=new[]{443}}}:
                    new object[]{new{ip="2001:db8::da",name="speed.cloudflare.com",scope="internet",@in=20_037_999,@out=5_008_208,ports=new[]{443}},new{ip="192.168.1.1",name=(string)null,scope="lan",@in=1200,@out=800,ports=new[]{53}}},
                scopes=new{internet=new{@in=20_037_999,@out=5_008_208},lan=new{@in=1200,@out=800},tailscale=new{@in=0,@out=0}},gaps=Array.Empty<object>()},
            "apps"=>new{v=1,ok=true,apps=Apps.ToArray(),truncated=false},
            "rows_range"=>new{v=1,ok=true,rows=Enumerable.Range(1,2).Select(i=>new{id=i,t=Minute(now.AddMinutes(-5)),app=24,ip="2001:db8::da",port=443,proto="tcp",iface="physical",@in=1000*i,@out=100*i,dns="speed.cloudflare.com",dns_match="same-pid-answer"}).ToArray(),
                truncated=true,next_after=2,retention_from=Minute(now.AddHours(-2)),complete_coverage=true,gaps=Array.Empty<object>()},
            _=>new{v=1,ok=false,error="unknown op "+op}
        };
        return JsonSerializer.Serialize(answer);
    }
}
#endif
