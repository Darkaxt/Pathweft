#if DEBUG
using System.IO;
using System.Text.Json;

namespace FileExplorer;

// #48 WU-10: the real Windows Update agent in a Windows Sandbox guest with networking. It searches, registers Microsoft
// Update, hides and unhides one update, installs one Defender definitions update and reads the history. It refuses to run
// anywhere but a Sandbox guest (the guest account's profile and the Coordinator work mapping), so the host is never changed.
// The guest command runs as System, so the worker side (WindowsUpdateAgent.Execute) is called directly.
internal static class WindowsUpdateGuestVerification
{
    internal static async Task<int> Run(string output)
    {
        output=Path.GetFullPath(output);
        if(!output.StartsWith(@"C:\Coordinator\Work\",StringComparison.OrdinalIgnoreCase)||!Directory.Exists(@"C:\Users\WDAGUtilityAccount"))
            throw new InvalidOperationException("The real Windows Update check runs only in a Windows Sandbox guest");
        var steps=new List<object>();bool passed=true;
        void Step(string name,bool ok,string detail){steps.Add(new{name,ok,detail});passed&=ok;File.WriteAllText(output,JsonSerializer.Serialize(new{passed,steps},new JsonSerializerOptions{WriteIndented=true}));}
        string Items(WuOperationResult r)=>string.Join("; ",r.Items.Select(i=>i.Title+": "+i.Result+(i.HResult!=0?" 0x"+i.HResult.ToString("X8"):"")+(string.IsNullOrEmpty(i.Message)?"":" ("+i.Message+")")));
        var agent=new WindowsUpdateAgent();var cancel=CancellationToken.None;
        try
        {
            var search=await agent.Search(WuSource.WindowsUpdate,false,cancel);
            Step("search-windows-update",search.Available.Length+search.Installed.Length>0,$"available {search.Available.Length}, installed {search.Installed.Length}, hidden {search.Hidden.Length}: "+string.Join(" | ",search.Available.Select(u=>u.Group+": "+u.Title)));

            bool before=await agent.MicrosoftUpdateRegistered(cancel);
            var register=WindowsUpdateAgent.Execute(new("register",[]),_=>{},cancel);
            bool after=await agent.MicrosoftUpdateRegistered(cancel);
            Step("register-microsoft-update",register.Items.Single().Result=="Registered"&&after,$"before {before}, after {after}; {Items(register)}");
            var microsoft=await agent.Search(WuSource.MicrosoftUpdate,false,cancel);
            Step("search-microsoft-update",microsoft.Available.Length+microsoft.Installed.Length>0,$"available {microsoft.Available.Length}, installed {microsoft.Installed.Length}, hidden {microsoft.Hidden.Length}");

            // The Defender definitions (Security Intelligence) update; a Defender platform update shares its classification.
            var definitions=search.Available.FirstOrDefault(u=>u.Group=="Definitions"&&u.Title.Contains("Security Intelligence",StringComparison.OrdinalIgnoreCase))
                ??search.Available.FirstOrDefault(u=>u.Group=="Definitions");
            var target=search.Available.FirstOrDefault(u=>u.Group!="Definitions"&&u.Id!=definitions?.Id)??definitions;
            if(target==null)Step("hide-unhide",false,"Windows Update offered no update to hide");
            else
            {
                var hide=WindowsUpdateAgent.Execute(new("hide",[target.Id]),_=>{},cancel);
                var hidden=await agent.Search(WuSource.WindowsUpdate,false,cancel);
                bool isHidden=hidden.Hidden.Any(u=>u.Id==target.Id)&&!hidden.Available.Any(u=>u.Id==target.Id);
                var unhide=WindowsUpdateAgent.Execute(new("unhide",[target.Id]),_=>{},cancel);
                var shown=await agent.Search(WuSource.WindowsUpdate,false,cancel);
                bool isShown=shown.Available.Any(u=>u.Id==target.Id)&&!shown.Hidden.Any(u=>u.Id==target.Id);
                Step("hide-unhide",hide.Items.Single().Result=="Hidden"&&isHidden&&unhide.Items.Single().Result=="Shown"&&isShown,
                    $"{target.Group} update; hide: {Items(hide)}, listed hidden {isHidden}; unhide: {Items(unhide)}, listed available {isShown}");
            }

            if(definitions==null)Step("install-definitions",false,"Windows Update offered no Defender definitions update");
            else
            {
                var phases=new HashSet<string>();
                var install=WindowsUpdateAgent.Execute(new("install",[definitions.Id]),p=>{lock(phases)phases.Add(p.Phase);},cancel);
                var item=install.Items.Single();
                var recheck=await agent.Search(WuSource.WindowsUpdate,false,cancel);
                bool offered=recheck.Available.Any(u=>u.Id==definitions.Id);
                var succeeded=(await agent.History(cancel)).Any(h=>h.Operation=="Install"&&h.Result=="Succeeded"&&h.Title==definitions.Title);
                Step("install-definitions",item.Result is "Installed" or "InstalledRestart"&&succeeded,$"{Items(install)}; phases {string.Join(", ",phases.Order())}; history Succeeded {succeeded}; offered again by the next search {offered}");
            }

            var history=await agent.History(cancel);
            bool recorded=definitions==null||history.Any(h=>h.Operation=="Install"&&h.Result.StartsWith("Succeeded")&&(definitions.Kb.Length==0||h.Kb==definitions.Kb));
            Step("history",history.Length>0&&recorded,$"{history.Length} entries; definitions install recorded {recorded}");
        }
        catch(Exception error){Step("exception",false,error.GetType().Name+": "+error.Message);}
        return passed?0:1;
    }
}
#endif
