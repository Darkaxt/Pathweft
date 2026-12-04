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
    bool networkDigestTruncated;
    Task networkDigestCheck=Task.CompletedTask;bool networkDigestChecking;
    // NET-20: the Log tab, the digest's notable programs and every first network activity, by day.
    readonly Grid logPage=new(){Margin=new(0,10,0,0)};
    readonly TextBlock networkDigestHeader=new(){FontSize=14,FontWeight=FontWeights.SemiBold,Margin=new(0,0,0,6),TextWrapping=TextWrapping.Wrap};
    readonly StackPanel networkDigestList=new();
    NetworkIdentity[] networkLogApps=[];
#if DEBUG
    internal Task NetworkDigestCheckNowForVerification(){CheckNetworkDigest();return networkDigestCheck;}
    internal NetworkDigestItem[] NetworkDigestForVerification=>networkDigest;
    internal string NetworkDigestHeaderForVerification=>networkDigestHeader.Text;
    internal Grid NetworkLogForVerification=>logPage;
    internal string NetworkLogTextForVerification=>string.Join("\n",networkDigestList.Children.OfType<FrameworkElement>().Select(e=>e is TextBlock t?t.Text:AutomationProperties.GetName(e)));
    internal void NetworkMuteForVerification(string target,bool mute)=>SetNetworkMute(target,mute);
    internal void NetworkSnoozeForVerification(string target)=>SnoozeNetwork(target);
    internal void ResetNetworkDigestForVerification(){networkDigestState=null;networkDigest=[];}
#endif

    void BuildNetworkLog()
    {
        logPage.RowDefinitions.Add(new(){Height=GridLength.Auto});logPage.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        networkDigestHeader.Text="New apps";networkDigestHeader.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        logPage.Children.Add(networkDigestHeader);
        var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=networkDigestList};
        AutomationProperties.SetName(scroll,"New apps with network activity");networkDigestList.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        Grid.SetRow(scroll,1);logPage.Children.Add(scroll);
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
            var (all,truncated)=NetworkIdentity.Parse(answer.Value);networkLogApps=all;
            var now=DateTimeOffset.UtcNow;
            var state=networkDigestState??=NetworkDigestState.Load();
            networkDigest=NetworkDigest.Classify(all,now-NetworkDigest.Window);networkDigestTruncated=truncated;
            long newest=all.Length==0?0:all.Max(a=>a.Id);
            // The first check records a baseline: identities seen before Pathweft looked are listed, not announced.
            if(state.After>=0)
            {
                var notable=networkDigest.Where(i=>i.Reason!=null&&i.App.Id>state.After&&!state.Quiet(i.App.Target,now)).ToArray();
                if(notable.Length>0)NetworkNotice?.Invoke(notable.Length==1
                    ?$"Network: {notable[0].App.Name} connected for the first time. {notable[0].Reason}. Nothing was blocked."
                    :$"Network: {notable.Length} programs to review ({string.Join(", ",notable.Take(3).Select(i=>i.App.Name))}{(notable.Length>3?", …":"")}). Nothing was blocked.");
            }
            if(newest>state.After||state.After<0){state.After=Math.Max(newest,0);state.Save();}
            ShowNetworkDigest();
        }
        finally{networkDigestChecking=false;}
    }

    void ShowNetworkLog(){if(networkDigestState==null)CheckNetworkDigest();else ShowNetworkDigest();}

    void ShowNetworkDigest()
    {
        var state=networkDigestState;if(state==null)return;
        var now=DateTimeOffset.UtcNow;
        int notable=networkDigest.Count(i=>i.Reason!=null);
        networkDigestHeader.Text=networkDigest.Length==0?"New apps · none in the last 7 days":$"New apps · {networkDigest.Length} in the last 7 days"+(notable>0?$" · {notable} to review":"")+(networkDigestTruncated?" · list cut at 10,000 identities":"");
        networkDigestList.Children.Clear();
        TextBlock Line(string text,bool muted=false)
        {
            var line=new TextBlock{Text=text,FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,2,0,2)};
            if(muted)line.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            return line;
        }
        void Item(string name,string detail,string target)
        {
            var row=new DockPanel{Margin=new(0,2,0,4)};
            bool isMuted=state.Muted.Contains(target);
            var mute=Action(isMuted?"Unmute":"Mute",()=>SetNetworkMute(target,!isMuted));mute.Margin=new(6,0,0,0);
            AutomationProperties.SetName(mute,(isMuted?"Unmute ":"Mute ")+name);DockPanel.SetDock(mute,Dock.Right);row.Children.Add(mute);
            if(!isMuted)
            {
                bool snoozed=state.Snoozed.TryGetValue(target,out var until)&&until>now.ToUnixTimeSeconds();
                var snooze=Action(snoozed?"Snoozed until "+DateTimeOffset.FromUnixTimeSeconds(until).ToLocalTime().ToString("d"):"Snooze 7 days",()=>SnoozeNetwork(target));
                snooze.IsEnabled=!snoozed;snooze.Margin=new(6,0,0,0);AutomationProperties.SetName(snooze,"Snooze "+name);DockPanel.SetDock(snooze,Dock.Right);row.Children.Add(snooze);
            }
            var text=new StackPanel();text.Children.Add(Line(name));text.Children.Add(Line(detail,muted:true));row.Children.Add(text);
            networkDigestList.Children.Add(row);
        }
        foreach(var i in networkDigest.Where(i=>i.Reason!=null))
            Item(i.App.Name,$"{i.Reason} · {i.App.Path} · first seen {i.App.FirstSeen.ToLocalTime():g}",i.App.Target);
        foreach(var group in networkDigest.Where(i=>i.Reason==null).GroupBy(i=>i.Group).OrderBy(g=>g.Key==NetworkDigest.BuildGroup).ThenBy(g=>g.Key,StringComparer.CurrentCultureIgnoreCase))
        {
            var names=group.Select(i=>i.App.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).ToArray();
            networkDigestList.Children.Add(Line($"{group.Key}: {names.Length} · {string.Join(", ",names.Take(8))}{(names.Length>8?", …":"")}"));
        }
        foreach(var target in state.Muted.Where(t=>!networkDigest.Any(i=>i.Reason!=null&&i.App.Target==t)).OrderBy(t=>t,StringComparer.OrdinalIgnoreCase))
            Item(Path.GetFileName(target),"Muted · "+target,target);
        if(networkDigestList.Children.Count==0)networkDigestList.Children.Add(Line("No program connected for the first time in the last 7 days.",muted:true));
        // Every first network activity of the last 30 days, newest first, by local day.
        var since=now-TimeSpan.FromDays(30);
        foreach(var day in networkLogApps.Where(a=>a.FirstSeen>=since).OrderByDescending(a=>a.FirstSeen).GroupBy(a=>a.FirstSeen.ToLocalTime().Date))
        {
            var heading=new TextBlock{Text=day.Key==DateTime.Today?"Today":day.Key==DateTime.Today.AddDays(-1)?"Yesterday":day.Key.ToString("D"),FontSize=13,FontWeight=FontWeights.SemiBold,Margin=new(0,12,0,4)};
            networkDigestList.Children.Add(heading);
            foreach(var app in day)
            {
                var row=new DockPanel{Margin=new(0,1,0,1)};
                var time=new TextBlock{Text=app.FirstSeen.ToLocalTime().ToString("t"),FontSize=12,Width=64};time.SetResourceReference(TextBlock.ForegroundProperty,"Muted");DockPanel.SetDock(time,Dock.Left);row.Children.Add(time);
                if(app.Path!=null){var icon=new Image{Width=16,Height=16,Margin=new(0,0,6,0),Source=Thumbnails.AppIcon(app.Path)};DockPanel.SetDock(icon,Dock.Left);row.Children.Add(icon);}
                string origin=app.Kind=="service"?"service":app.Kind!="app"?app.Kind:app.Signed?app.Publisher??"signed":"unsigned"+(NetworkDigest.BuildOrScratch(app.Path)?" · build or scratch folder":"");
                var detail=new TextBlock{Text=origin,FontSize=11,Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};detail.SetResourceReference(TextBlock.ForegroundProperty,"Muted");DockPanel.SetDock(detail,Dock.Right);row.Children.Add(detail);
                row.Children.Add(new TextBlock{Text=app.Name,FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=app.Path??app.Key});
                AutomationProperties.SetName(row,$"{app.FirstSeen.ToLocalTime():g} {app.Name}, {origin}");
                networkDigestList.Children.Add(row);
            }
        }
    }

    void SetNetworkMute(string target,bool mute)
    {
        var state=networkDigestState??=NetworkDigestState.Load();
        if(mute){state.Muted.Add(target);state.Snoozed.Remove(target);}else state.Muted.Remove(target);
        state.Save();ShowNetworkDigest();
    }

    void SnoozeNetwork(string target)
    {
        var state=networkDigestState??=NetworkDigestState.Load();
        state.Snoozed[target]=(DateTimeOffset.UtcNow+NetworkDigest.Snooze).ToUnixTimeSeconds();
        foreach(var old in state.Snoozed.Where(s=>s.Value<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()).Select(s=>s.Key).ToArray())state.Snoozed.Remove(old);
        state.Save();ShowNetworkDigest();
    }
}
