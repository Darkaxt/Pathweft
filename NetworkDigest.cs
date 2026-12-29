using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FileExplorer;

// NET-11: new-app reporting without blocking. The service records each app
// identity's first network activity (apps op, first_seen). Pathweft reads the
// identities, groups the new ones (build and scratch programs, signed apps by
// publisher) and notifies only for an unsigned program outside build and scratch
// folders, or a program path whose publisher or signature changed. Mute and
// snooze apply to a program path. New programs are never blocked or delayed automatically.
internal sealed record NetworkIdentity(long Id,string Key,string Kind,string Name,string Path,string Publisher,bool Signed,DateTimeOffset FirstSeen)
{
    internal string Target=>(Path??Key).ToLowerInvariant();
    internal static (NetworkIdentity[] Apps,bool Truncated) Parse(JsonElement root)
    {
        if(!root.TryGetProperty("apps",out var apps)||apps.ValueKind!=JsonValueKind.Array)return([],false);
        string Text(JsonElement a,string name)=>a.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
        var list=apps.EnumerateArray().Select(a=>new NetworkIdentity(NetworkTraffic.Long(a,"id"),Text(a,"key")??"",Text(a,"kind")??"",Text(a,"name")??"?",Text(a,"path"),Text(a,"publisher"),
            a.TryGetProperty("signed",out var s)&&s.ValueKind==JsonValueKind.True,DateTimeOffset.TryParse(Text(a,"first_seen"),out var f)?f:DateTimeOffset.MinValue)).ToArray();
        return(list,root.TryGetProperty("truncated",out var t)&&t.ValueKind==JsonValueKind.True);
    }
}

// One new identity in the digest. Reason is set for a notable one.
internal sealed record NetworkDigestItem(NetworkIdentity App,string Group,string Reason);

internal static class NetworkDigest
{
    internal const string BuildGroup="Build and scratch programs",ServiceGroup="Services",UnsignedGroup="Unsigned programs";
    internal static readonly TimeSpan Window=TimeSpan.FromDays(7),Snooze=TimeSpan.FromDays(7);
    static readonly HashSet<string> BuildFolders=new(StringComparer.OrdinalIgnoreCase){"target","bin","obj","build","dist","temp","tmp"};

    // A project build tree (target\, bin\, obj\, build\, dist\) or a temp folder.
    internal static bool BuildOrScratch(string path)
    {
        if(string.IsNullOrEmpty(path))return false;
        var parts=path.Split('\\','/');
        for(int i=0;i<parts.Length-1;i++)if(BuildFolders.Contains(parts[i]))return true;
        string temp=System.IO.Path.GetTempPath();
        return temp.Length>3&&path.StartsWith(temp,StringComparison.OrdinalIgnoreCase);
    }

    // The identities first seen at or after since, grouped; notable ones carry a reason.
    internal static NetworkDigestItem[] Classify(IReadOnlyList<NetworkIdentity> all,DateTimeOffset since)
    {
        var byPath=all.Where(a=>a.Path!=null).ToLookup(a=>a.Path,StringComparer.OrdinalIgnoreCase);
        var items=new List<NetworkDigestItem>();
        foreach(var app in all)
        {
            if(app.FirstSeen<since)continue;
            if(app.Kind=="service"){items.Add(new(app,ServiceGroup,null));continue;}
            if(app.Kind!="app"||app.Path==null)continue;
            var earlier=byPath[app.Path].Where(o=>o.Id<app.Id&&(o.Signed!=app.Signed||!string.Equals(o.Publisher,app.Publisher,StringComparison.OrdinalIgnoreCase))).OrderByDescending(o=>o.Id).FirstOrDefault();
            string group=app.Signed?app.Publisher??"Signed programs":BuildOrScratch(app.Path)?BuildGroup:UnsignedGroup;
            if(earlier!=null)items.Add(new(app,group,$"Publisher changed: was {Signer(earlier)}, now {Signer(app)}"));
            else items.Add(new(app,group,group==UnsignedGroup?"Unsigned program outside build and scratch folders":null));
        }
        return items.OrderBy(i=>i.Reason==null).ThenBy(i=>i.Group,StringComparer.CurrentCultureIgnoreCase).ThenByDescending(i=>i.App.FirstSeen).ToArray();
    }
    static string Signer(NetworkIdentity a)=>a.Signed?a.Publisher??"signed":"unsigned";
}

// Last reviewed identity, muted program paths and snoozes, in the profile folder.
internal sealed class NetworkDigestState
{
    public long After{get;set;}=-1;
    public HashSet<string> Muted{get;set;}=new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string,long> Snoozed{get;set;}=new(StringComparer.OrdinalIgnoreCase);
    static string File=>Path.Combine(Settings.Dir,"network-digest.json");
    internal static NetworkDigestState Load()
    {
        try
        {
            var state=JsonSerializer.Deserialize<NetworkDigestState>(System.IO.File.ReadAllText(File))??new();
            state.Muted=new(state.Muted??[],StringComparer.OrdinalIgnoreCase);state.Snoozed=new(state.Snoozed??[],StringComparer.OrdinalIgnoreCase);
            return state;
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException){return new();}
    }
    internal void Save()
    {
        try{Directory.CreateDirectory(Settings.Dir);System.IO.File.WriteAllText(File,JsonSerializer.Serialize(this));}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
    }
    internal bool Quiet(string target,DateTimeOffset now)=>Muted.Contains(target)||Snoozed.TryGetValue(target,out var until)&&until>now.ToUnixTimeSeconds();
}

internal sealed partial class PerformancePanel
{
    // Raised with the text of a notification about notable new programs.
    internal event Action<string> NetworkNotice;
    internal bool AutomaticNetworkDigest=true;
    readonly DispatcherTimer networkDigestTimer=new(){Interval=TimeSpan.FromSeconds(30)};
    NetworkDigestState networkDigestState;
    NetworkDigestItem[] networkDigest=[];
    Task networkDigestCheck=Task.CompletedTask;bool networkDigestChecking,protectDigestDirty;
    // NET-20, NET-42, NET-68: the new-app digest behind the notices, the Protect rows' review marks and the
    // Protect widget's new-apps badge. It has no panel of its own: the Log tab and the Protect card are dropped.
#if DEBUG
    internal Task NetworkDigestCheckNowForVerification(){CheckNetworkDigest();return networkDigestCheck;}
    internal NetworkDigestItem[] NetworkDigestForVerification=>networkDigest;
    internal void NetworkMuteForVerification(string target,bool mute)=>SetNetworkMute(target,mute);
    internal void NetworkSnoozeForVerification(string target)=>SnoozeNetwork(target,DateTimeOffset.UtcNow+NetworkDigest.Snooze);
    internal void ResetNetworkDigestForVerification(){networkDigestState=null;networkDigest=[];}
#endif

    void BuildNetworkDigest()
    {
        networkDigestTimer.Tick+=(_,_)=>{networkDigestTimer.Interval=TimeSpan.FromMinutes(5);CheckNetworkDigest();};
        Loaded+=(_,_)=>{if(AutomaticNetworkDigest&&!disposed)networkDigestTimer.Start();};
    }

    void CheckNetworkDigest()
    {
        if(disposed||networkDigestChecking)return;
        networkDigestChecking=true;networkDigestCheck=CheckNetworkDigestAsync();
    }

    async Task CheckNetworkDigestAsync()
    {
        try
        {
            JsonElement? answer;
            try{answer=await networkClient.RequestAsync("apps",null,CancellationToken.None);}
            catch(InvalidOperationException){return;}
            if(disposed||answer==null)return;
            var (all,_)=NetworkIdentity.Parse(answer.Value);
            var now=DateTimeOffset.UtcNow;
            var state=networkDigestState??=NetworkDigestState.Load();
            networkDigest=NetworkDigest.Classify(all,now-NetworkDigest.Window);
            long newest=all.Length==0?0:all.Max(a=>a.Id);
            // The first check records a baseline: identities seen before Pathweft looked are listed, not announced.
            if(state.After>=0)
            {
                var notable=networkDigest.Where(i=>i.Reason!=null&&i.App.Id>state.After&&!state.Quiet(i.App.Target,now)).ToArray();
                if(notable.Length>0&&!(NetworkAlertOn("app_new")&&NetworkPrefs.Shared.Notify.Contains("app_new")))NetworkNotice?.Invoke(notable.Length==1
                    ?$"Network: {notable[0].App.Name} connected for the first time. {notable[0].Reason}. Nothing was blocked."
                    :$"Network: {notable.Length} programs to review ({string.Join(", ",notable.Take(3).Select(i=>i.App.Name))}{(notable.Length>3?", …":"")}). Nothing was blocked.");
            }
            if(newest>state.After||state.After<0){state.After=Math.Max(newest,0);state.Save();}
            ShowNetworkDigest();
        }
        finally{networkDigestChecking=false;}
    }

    void ShowNetworkDigest()
    {
        if(networkDigestState==null)return;
        // NET-42: the Protect rows show the review marks and the mute state; NET-68: the widget's badge the new apps.
        if(selected==Network&&networkTab==1){protectDigestDirty=false;ShowProtect();}
        else protectDigestDirty=true;
        RefreshProtectCard();
    }

    void SetNetworkMute(string target,bool mute)
    {
        var state=networkDigestState??=NetworkDigestState.Load();
        if(mute){state.Muted.Add(target);state.Snoozed.Remove(target);}else state.Muted.Remove(target);
        state.Save();ShowNetworkDigest();
    }

    // null ends it.
    void SnoozeNetwork(string target,DateTimeOffset? until)
    {
        var state=networkDigestState??=NetworkDigestState.Load();
        if(until is {} end)state.Snoozed[target]=end.ToUnixTimeSeconds();else state.Snoozed.Remove(target);
        foreach(var old in state.Snoozed.Where(s=>s.Value<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()).Select(s=>s.Key).ToArray())state.Snoozed.Remove(old);
        state.Save();ShowNetworkDigest();
    }
}
