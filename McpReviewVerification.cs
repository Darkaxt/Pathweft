#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace FileExplorer;

// MCP-10, MCP-11: the Control D and firewall tools on the --performance-mcp server, in a child process with a scratch
// profile. PATHWEFT_VERIFY_MCP_REVIEW answers every review window without showing it (apply or decline), so nothing
// appears on the owner's desktop; Control D is the loopback fake with a test-only credential, the firewall the fake pipe.
public partial class MainWindow
{
    static async Task McpSession(Action<bool,string> check,string label,string profile,IReadOnlyDictionary<string,string> environment,Func<Func<string,object,Task<JsonElement>>,Task> body)
    {
        var start=new ProcessStartInfo(Program.Executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        start.ArgumentList.Add("--performance-mcp");start.Environment["PATHWEFT_PROFILE"]=profile;
        foreach(var (key,value) in environment)start.Environment[key]=value;
        using var child=Process.Start(start);var errors=child.StandardError.ReadToEndAsync();int id=0;
        async Task<JsonElement> Call(string method,object parameters)
        {
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=++id,method,@params=parameters}));await child.StandardInput.FlushAsync();
            using var response=JsonDocument.Parse(await child.StandardOutput.ReadLineAsync()??"{}");return response.RootElement.Clone();
        }
        var hello=await Call("initialize",new{protocolVersion="2025-06-18",capabilities=new{},clientInfo=new{name="Pathweft "+label+" check",version="1"}});
        await child.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");await child.StandardInput.FlushAsync();
        string told=hello.GetProperty("result").GetProperty("instructions").GetString();
        var writing=(await Call("tools/list",new{})).GetProperty("result").GetProperty("tools").EnumerateArray().Where(t=>!t.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()).Select(t=>t.GetProperty("name").GetString()).ToArray();
        check(writing.Contains("download_request")&&writing.All(told.Contains),label+" the introduction names every tool that changes something: "+string.Join(", ",writing.Where(n=>!told.Contains(n))));
        try{await body(Call);}
        finally
        {
            child.StandardInput.Close();
            if(!child.WaitForExit(30_000))child.Kill(true);
            await child.WaitForExitAsync();
        }
        string stderr=await errors;
        check(child.ExitCode==0&&stderr.Length==0,label+" MCP server exits cleanly: "+stderr[..Math.Min(4000,stderr.Length)]);
    }

    static (bool Error,JsonElement Data,string Text) McpResult(JsonElement reply)
    {
        var result=reply.GetProperty("result");string text=result.GetProperty("content")[0].GetProperty("text").GetString();
        bool error=result.GetProperty("isError").GetBoolean();
        return(error,error?default:JsonDocument.Parse(text).RootElement.Clone(),text);
    }
    static Task<JsonElement> McpTool(Func<string,object,Task<JsonElement>> call,string name,object arguments)=>call("tools/call",new{name,arguments});
    static string Short(string text)=>text[..Math.Min(400,text.Length)];

    // MCP-10, MCP-11 for Control D: run while VerifyControlD185's fake, test credential and collected log are live.
    static async Task VerifyControlDMcp(Action<bool,string> check,FakeControlD fake,long now)
    {
        string profile=Path.Combine(Settings.Dir,"mcp-controld");
        if(Directory.Exists(profile))Directory.Delete(profile,true);
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile,"settings.txt"),"performance.record=0\ncontrold=1\ncontrold.endpoint=fixturehome\ncontrold.days=1\n");
        using(var source=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=ControlDStore.FilePath,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString()))
        using(var copy=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(profile,"controld.db"),Pooling=false}.ToString()))
        {source.Open();copy.Open();source.BackupDatabase(copy);}
        string from=DateTimeOffset.FromUnixTimeSeconds(now-600).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),to=DateTimeOffset.FromUnixTimeSeconds(now+60).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        const string Host="mcp.example.com";
        lock(fake.Rules)fake.Rules.Remove(Host);
        (int Do,int Status,int? Group,string Comment)? Rule(){lock(fake.Rules)return fake.Rules.TryGetValue(Host,out var r)?r:null;}
        var environment=new Dictionary<string,string>{["PATHWEFT_VERIFY_CONTROLD"]=fake.Base+"|"+ControlDApi.TokenTarget,["PATHWEFT_VERIFY_MCP_REVIEW"]="apply"};
        await McpSession(check,"MCP-10",profile,environment,async call=>
        {
            var tools=(await call("tools/list",new{})).GetProperty("result").GetProperty("tools").EnumerateArray().ToDictionary(t=>t.GetProperty("name").GetString());
            bool Hint(string tool,string hint)=>tools[tool].GetProperty("annotations").GetProperty(hint).GetBoolean();
            check(tools.ContainsKey("get_controld_decisions")&&Hint("get_controld_decisions","readOnlyHint")&&!Hint("get_controld_decisions","openWorldHint")
                &&!Hint("set_controld_rule","readOnlyHint")&&Hint("set_controld_rule","destructiveHint")&&Hint("set_controld_rule","openWorldHint")&&!Hint("set_controld_rule","idempotentHint")
                &&!Hint("set_firewall_block","readOnlyHint")&&Hint("set_firewall_block","destructiveHint"),"MCP-11 the write tools are listed as changing things, the read tools as read-only");
            var status=McpResult(await McpTool(call,"get_controld_status",new{}));
            check(!status.Error&&status.Data.GetProperty("token_saved").GetBoolean()&&!status.Data.GetProperty("write_token_needed").GetBoolean()&&status.Data.GetProperty("main_endpoint").GetString()=="fixturehome"
                &&status.Data.GetProperty("endpoints").GetArrayLength()==2&&!status.Text.Contains(FakeControlD.Token),"MCP-10 get_controld_status: token saved, never shown, the endpoints: "+Short(status.Text));
            var domain=McpResult(await McpTool(call,"get_controld_decisions",new{from,to,endpoint="Home PC",domain="example.com",limit=2}));
            var rows=domain.Error?[]:domain.Data.GetProperty("rows").EnumerateArray().ToArray();
            check(!domain.Error&&rows.Length==2&&domain.Data.GetProperty("total").GetInt32()>=4&&domain.Data.GetProperty("has_more").GetBoolean()&&domain.Data.GetProperty("next_offset").GetInt32()==2
                &&rows.All(r=>r.GetProperty("domain").GetString() is {} d&&(d=="example.com"||d.EndsWith(".example.com")))&&rows.All(r=>r.GetProperty("endpoint_name").GetString()=="Home PC"),
                "MCP-10 get_controld_decisions: a domain with its subdomains on one endpoint, paged: "+Short(domain.Text));
            var blocked=McpResult(await McpTool(call,"get_controld_decisions",new{from,to,decision="blocked"}));
            var blockedRows=blocked.Error?[]:blocked.Data.GetProperty("rows").EnumerateArray().ToArray();
            check(!blocked.Error&&blockedRows.Length==2&&blockedRows.All(r=>r.GetProperty("decision").GetString()=="blocked")&&blockedRows.Any(r=>r.GetProperty("domain").GetString()=="ads.example.net"),
                "MCP-10 get_controld_decisions: only blocked decisions: "+Short(blocked.Text));
            var summary=McpResult(await McpTool(call,"get_controld_summary",new{from,to,endpoint="fixturehome"}));
            int Count(string decision)=>summary.Data.GetProperty("counts").EnumerateArray().First(c=>c.GetProperty("decision").GetString()==decision).GetProperty("count").GetInt32();
            check(!summary.Error&&Count("blocked")==2&&Count("redirected")==1&&Count("failed")==1
                &&summary.Data.GetProperty("top").EnumerateArray().First(t=>t.GetProperty("decision").GetString()=="blocked").GetProperty("domains").EnumerateArray().Any(d=>d.GetProperty("domain").GetString()=="ads.example.net"),
                "MCP-10 get_controld_summary: counts per decision and the top domains: "+Short(summary.Text));
            var bad=McpResult(await McpTool(call,"get_controld_decisions",new{decision="maybe"}));
            var badDomain=McpResult(await McpTool(call,"get_controld_rule",new{domain="not a domain"}));
            check(bad.Error&&badDomain.Error,"MCP-10 an unknown decision class and an invalid domain are refused");
            var rule=McpResult(await McpTool(call,"get_controld_rule",new{domain=Host}));
            check(!rule.Error&&rule.Data.GetProperty("rule").ValueKind==JsonValueKind.Null&&rule.Data.GetProperty("profile").GetString()=="Home profile"
                &&rule.Data.GetProperty("folders").EnumerateArray().Any(f=>f.GetString()=="Fixture folder"),"MCP-10 get_controld_rule: no rule yet, the profile and its folders: "+Short(rule.Text));
            int writes=fake.Writes;
            var block=McpResult(await McpTool(call,"set_controld_rule",new{domain=Host,action="block"}));
            check(!block.Error&&block.Data.GetProperty("state").GetString()=="Confirmed"&&Rule() is (0,1,null,"")&&fake.Writes==writes+1&&!block.Text.Contains(FakeControlD.Token),
                "MCP-11 set_controld_rule block, applied in the review: Confirmed and written once: "+Short(block.Text));
            var edit=McpResult(await McpTool(call,"set_controld_rule",new{domain=Host,action="allow",folder="Fixture folder",comment="mcp note"}));
            check(!edit.Error&&edit.Data.GetProperty("state").GetString()=="Confirmed"&&Rule() is (1,1,7,"mcp note")&&edit.Data.GetProperty("after").GetProperty("folder").GetString()=="Fixture folder",
                "MCP-11 set_controld_rule allow with a folder and comment goes through the Edit review: "+Short(edit.Text));
            writes=fake.Writes;
            var same=McpResult(await McpTool(call,"set_controld_rule",new{domain=Host,action="allow",folder="Fixture folder",comment="mcp note"}));
            var folder=McpResult(await McpTool(call,"set_controld_rule",new{domain=Host,action="allow",folder="No such folder"}));
            check(!same.Error&&same.Data.GetProperty("state").GetString()=="Nothing to change"&&folder.Error&&fake.Writes==writes,"MCP-11 the same rule again changes nothing; an unknown folder is refused: "+Short(same.Text));
            var remove=McpResult(await McpTool(call,"set_controld_rule",new{domain=Host,action="remove"}));
            check(!remove.Error&&remove.Data.GetProperty("state").GetString()=="Confirmed"&&Rule()==null,"MCP-11 set_controld_rule remove: Confirmed and gone: "+Short(remove.Text));
        });
        environment["PATHWEFT_VERIFY_MCP_REVIEW"]="decline";
        await McpSession(check,"MCP-11",profile,environment,async call=>
        {
            int writes=fake.Writes;
            var declined=McpResult(await McpTool(call,"set_controld_rule",new{domain=Host,action="block"}));
            check(!declined.Error&&declined.Data.GetProperty("state").GetString()=="Declined"&&fake.Writes==writes&&Rule()==null,"MCP-11 a review closed without Apply: Declined, nothing written: "+Short(declined.Text));
        });
        Directory.Delete(profile,true);
    }

    // MCP-11 for the firewall: set_firewall_block through the fake network service's pipe.
    static async Task VerifyFirewallMcp(Action<bool,string> check)
    {
        var fake=new FakeNetworkService("Pathweft.Network.Verify."+Guid.NewGuid().ToString("N"));
        fake.Apps.Add(new{id=24,key="signed:curl",kind="app",name="The curl executable",path=@"C:\Windows\System32\curl.exe",publisher="Microsoft Windows",signed=true});
        fake.Apps.Add(new{id=9,key="tunnel",kind="tunnel",name="Tailscale tunnel overhead",path=(string)null,publisher=(string)null,signed=false});
        using var stop=new CancellationTokenSource();
        var serving=fake.Serve(stop.Token);
        string profile=Path.Combine(Settings.Dir,"mcp-firewall");Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile,"settings.txt"),"performance.record=0\n");
        int Sets(int from)=>fake.Requests.Skip(from).Count(r=>r.Contains("\"op\":\"protect_set\""));
        try
        {
            var environment=new Dictionary<string,string>{["PATHWEFT_VERIFY_NETWORK_PIPE"]=fake.Name,["PATHWEFT_VERIFY_MCP_REVIEW"]="apply",["PATHWEFT_VERIFY_FIREWALL_DEFAULT"]="in"};
            await McpSession(check,"MCP-11 firewall",profile,environment,async call=>
            {
                var empty=McpResult(await McpTool(call,"get_firewall_blocks",new{}));
                check(!empty.Error&&empty.Data.GetProperty("on").GetBoolean()&&empty.Data.GetProperty("rules").GetArrayLength()==0,"MCP-11 get_firewall_blocks with no blocks: "+Short(empty.Text));
                int before=fake.Requests.Count;
                var block=McpResult(await McpTool(call,"set_firewall_block",new{app=24,direction="out",block=true}));
                check(!block.Error&&block.Data.GetProperty("state").GetString()=="Confirmed"&&block.Data.GetProperty("after").GetString()=="blocked"
                    &&fake.Requests.Skip(before).Any(r=>r.Contains("\"op\":\"protect_set\"")&&r.Contains("\"app\":24")&&r.Contains("\"dir\":\"out\"")&&r.Contains("\"block\":true")),
                    "MCP-11 set_firewall_block, applied in the review: protect_set sent, read back Confirmed: "+Short(block.Text));
                var listed=McpResult(await McpTool(call,"get_firewall_blocks",new{}));
                check(!listed.Error&&listed.Data.GetProperty("rules").EnumerateArray().Any(r=>r.GetProperty("app").GetInt64()==24&&r.GetProperty("direction").GetString()=="out"&&r.GetProperty("app_name").GetString()=="The curl executable"),
                    "MCP-11 get_firewall_blocks lists the block with the app's name: "+Short(listed.Text));
                before=fake.Requests.Count;
                var tunnel=McpResult(await McpTool(call,"set_firewall_block",new{app=9,direction="out",block=true}));
                var unknown=McpResult(await McpTool(call,"set_firewall_block",new{app=999,direction="in",block=true}));
                var badDirection=McpResult(await McpTool(call,"set_firewall_block",new{app=24,direction="both",block=true}));
                check(tunnel.Error&&unknown.Error&&badDirection.Error&&Sets(before)==0,"MCP-11 a tunnel, an unknown app and an unknown direction are refused without a request: "+Short(tunnel.Text));
                // NET-76: allowing incoming traffic that Windows Firewall's default blocks adds Pathweft's allow rule.
                before=fake.Requests.Count;
                var allow=McpResult(await McpTool(call,"set_firewall_block",new{app=24,direction="in",block=false}));
                check(!allow.Error&&allow.Data.GetProperty("state").GetString()=="Confirmed"&&allow.Text.Contains("allow rule")
                    &&fake.Requests.Skip(before).Any(r=>r.Contains("\"op\":\"protect_set\"")&&r.Contains("\"dir\":\"in\"")&&r.Contains("\"allow\":true"))&&fake.Allows.Any(a=>a.App==24&&a.Dir=="in"),
                    "NET-76 set_firewall_block allow on a default-blocked direction adds Pathweft's allow rule, Confirmed: "+Short(allow.Text));
                before=fake.Requests.Count;
                var again=McpResult(await McpTool(call,"set_firewall_block",new{app=24,direction="in",block=false}));
                check(!again.Error&&again.Data.GetProperty("state").GetString()=="Nothing to change"&&Sets(before)==0,"NET-76 allowing it again changes nothing: "+Short(again.Text));
            });
            environment["PATHWEFT_VERIFY_MCP_REVIEW"]="decline";
            await McpSession(check,"MCP-11 firewall",profile,environment,async call=>
            {
                int before=fake.Requests.Count;
                var declined=McpResult(await McpTool(call,"set_firewall_block",new{app=24,direction="out",block=false}));
                var same=McpResult(await McpTool(call,"set_firewall_block",new{app=24,direction="out",block=true}));
                check(!declined.Error&&declined.Data.GetProperty("state").GetString()=="Declined"&&!same.Error&&same.Data.GetProperty("state").GetString()=="Nothing to change"&&Sets(before)==0
                    &&fake.Rules.Any(r=>r.App==24&&r.Dir=="out"),"MCP-11 a declined review sends nothing; blocking an already blocked app changes nothing: "+Short(declined.Text)+" | "+Short(same.Text));
            });
        }
        finally{stop.Cancel();await serving;}
    }
}
#endif
