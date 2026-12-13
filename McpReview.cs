using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FileExplorer;

// MCP-11: the review windows of the MCP write tools. The MCP server has no window of its own, so the first write
// request starts one UI thread with Pathweft's styles and palette; each change is shown there and applied only when
// the owner presses Apply. A window left unanswered for McpReview.Wait, or whose request is cancelled (the client
// closed stdin), closes and nothing changes.
internal static class McpReview
{
    internal static TimeSpan Wait=TimeSpan.FromMinutes(10);
    internal const string Asked="Asked by an agent through Pathweft's MCP";
    static Dispatcher ui;static readonly object sync=new();

    static Dispatcher Ui()
    {
        lock(sync)
        {
            if(ui!=null)return ui;
            var ready=new TaskCompletionSource<Dispatcher>();
            var thread=new Thread(()=>
            {
                try
                {
                    var app=new App{ShutdownMode=ShutdownMode.OnExplicitShutdown};app.InitializeComponent();
                    Appearance.Initialize();
                    ready.SetResult(Dispatcher.CurrentDispatcher);
                }
                catch(Exception error){ready.SetException(error);return;}
                Dispatcher.Run();
            }){IsBackground=true,Name="MCP review"};
            thread.SetApartmentState(ApartmentState.STA);thread.Start();
            ui=ready.Task.GetAwaiter().GetResult();
            return ui;
        }
    }

    // Runs a review on the UI thread; the token closes it unanswered after Wait or when the request is cancelled.
    // TimedOut tells an unanswered window from one the owner closed.
    internal static async Task<(T Result,bool TimedOut)> Show<T>(Func<CancellationToken,Task<T>> review,CancellationToken cancel)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);limit.CancelAfter(Wait);
        var result=await Ui().InvokeAsync(()=>review(limit.Token)).Task.Unwrap();
        return(result,limit.IsCancellationRequested&&!cancel.IsCancellationRequested);
    }

    // The chip that says who asked for the change.
    internal static FrameworkElement Origin(string text)
    {
        var panel=new WrapPanel{Margin=new(0,0,0,8)};
        panel.Children.Add(MaintenanceDialogParts.Pill(text,"Accent"));
        AutomationProperties.SetName(panel,text);
        return panel;
    }

    // The answer a write tool returns: the state, why, and what the review showed.
    internal static object Answer(string state,string detail,object review,object after)=>new{state,detail,review,after};

#if DEBUG
    // Verification of the MCP server process: PATHWEFT_VERIFY_MCP_REVIEW=apply or decline answers every review
    // without showing it; PATHWEFT_VERIFY_CONTROLD=<fake base>|<test credential target> points Control D at the fake.
    internal static void UseVerification()
    {
        if(Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_CONTROLD") is {Length:>0} controld&&controld.Split('|') is [var baseUri,var target])
        {
            ControlDApi.ApiBase=new Uri(baseUri+"api/");ControlDApi.AnalyticsBase=instance=>new Uri(baseUri+"analytics/"+instance+"/");ControlDApi.TokenTarget=target;
        }
        if(Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_MCP_REVIEW") is not {Length:>0} mode)return;
        bool apply=mode=="apply";
        ControlDChangeWindow.ShownForVerification=window=>apply?window.ApplyForVerification():Task.CompletedTask;
        FirewallChangeWindow.ShownForVerification=window=>apply?window.ApplyForVerification():Task.CompletedTask;
    }
#endif
}

// MCP-11: a firewall change asked for through the MCP: the app (name, path, publisher, signature), the direction and
// the state now and after as chips. Apply sends protect_set to the network service, which accepts it only from the
// installed Pathweft, then reads Pathweft's rules back; the result is Confirmed or Not confirmed and never retried.
internal sealed class FirewallChangeWindow : Window
{
    internal sealed record Target(long App,string Name,string Path,string Publisher,bool Signed,string Dir,bool Block,bool BlockedNow,bool ProtectOn);
    internal sealed record Outcome(string State,string Detail,bool? BlockedAfter)
    {
        internal string Tone=>State=="Confirmed"?"NetworkAllowed":State=="Not applied"?"TransferWarn":"RiskHigh";
    }
    readonly Target target;readonly NetworkClient client;
    readonly StackPanel result=new();
    readonly Button apply=new(){Content="Apply",MinHeight=34,MinWidth=110,Margin=new(0,0,8,0)},cancel=new(){Content="Cancel",MinHeight=34,MinWidth=92,IsCancel=true,IsDefault=true};
    internal Outcome Result{get;private set;}
    internal Task Applying{get;private set;}=Task.CompletedTask;
    internal string[] Rows{get;}
#if DEBUG
    internal static Func<FirewallChangeWindow,Task> ShownForVerification;
    internal Task ApplyForVerification(){ApplyNow();return Applying;}
#endif

    internal static string Traffic(string dir)=>dir=="in"?"incoming":"outgoing";

    internal static async Task<Outcome> Ask(Target target,NetworkClient client,CancellationToken cancel)
    {
        var window=new FirewallChangeWindow(target,client);
#if DEBUG
        if(ShownForVerification!=null){await ShownForVerification(window);await window.Applying;return window.Result;}
#endif
        using var closing=cancel.Register(()=>window.Dispatcher.BeginInvoke(()=>{if(window.Applying.IsCompleted&&window.IsVisible)window.Close();}));
        window.ShowDialog();
        await window.Applying;
        return window.Result;
    }

    FirewallChangeWindow(Target target,NetworkClient client)
    {
        this.target=target;this.client=client;
        Title="Firewall — Pathweft";Width=540;MinWidth=380;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;ShowInTaskbar=true;Topmost=true;
        var body=new StackPanel();var surface=new Border{Background=MainWindow.Tint(),Padding=new(20),Child=body};Content=surface;
        string traffic=Traffic(target.Dir);
        body.Children.Add(new TextBlock{Text=target.Block?$"Block {traffic} traffic for {target.Name}?":$"Allow {traffic} traffic for {target.Name} again?",
            FontSize=18,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,8)});
        body.Children.Add(McpReview.Origin(McpReview.Asked));
        var list=new StackPanel();body.Children.Add(list);
        var app=MaintenanceDialogParts.Row(target.Name,target.Path??"No program path",target.Name+" "+(target.Path??""),
            MaintenanceDialogParts.Pill(target.Signed?"Signed":"Unsigned",target.Signed?"NetworkAllowed":"TransferWarn"),
            MaintenanceDialogParts.Pill(string.IsNullOrEmpty(target.Publisher)?"No publisher":target.Publisher,"Muted"));
        string now=target.BlockedNow?"Blocked":"Allowed",after=target.Block?"Blocked":"Allowed";
        var change=MaintenanceDialogParts.Row(char.ToUpperInvariant(traffic[0])+traffic[1..]+" traffic","Pathweft's own firewall rule for this program",$"{traffic}: {now} → {after}",
            MaintenanceDialogParts.Pill(now,target.BlockedNow?"TransferError":"NetworkAllowed"),MaintenanceDialogParts.Pill("→","Muted"),MaintenanceDialogParts.Pill(after,target.Block?"TransferError":"NetworkAllowed"));
        list.Children.Add(app);list.Children.Add(change);
        Rows=[$"{target.Name}: {target.Path}",$"{traffic}: {now} → {after}"];
        // Protect off keeps the rule but does not enforce it; another program's rules are not Pathweft's to change.
        if(target.Block&&!target.ProtectOn)result.Children.Add(MaintenanceDialogParts.Callout("Protect is off in Pathweft, so the rule is kept but not enforced until Protect is on.","TransferWarn"));
        else if(!target.Block)result.Children.Add(MaintenanceDialogParts.Callout("Other rules in Windows Defender Firewall can still block this program.","Muted"));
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
        var working=MaintenanceDialogParts.Callout("Changing the firewall rule, then reading Pathweft's rules back…","Muted");result.Children.Add(working);
        Result=await Change(target,client);
        result.Children.Remove(working);
        result.Children.Add(MaintenanceDialogParts.Callout(Result.State+": "+Result.Detail,Result.Tone));
        apply.Visibility=Visibility.Collapsed;cancel.Content="Close";
    }

    // Whether Pathweft's rule for the app and direction is present, from protect_list.
    internal static bool Blocked(JsonElement list,long app,string dir)=>
        list.TryGetProperty("rules",out var rules)&&rules.ValueKind==JsonValueKind.Array
        &&rules.EnumerateArray().Any(r=>NetworkTraffic.Long(r,"app")==app&&r.TryGetProperty("dir",out var d)&&d.GetString()==dir&&(!r.TryGetProperty("present",out var p)||p.ValueKind!=JsonValueKind.False));

    static async Task<Outcome> Change(Target target,NetworkClient client)
    {
        string traffic=Traffic(target.Dir);
        string failure=null;
        try
        {
            if(await client.RequestAsync("protect_set",new{app=target.App,dir=target.Dir,block=target.Block},CancellationToken.None)==null)
                return new("Not applied",(client.LastError??"The Pathweft network monitor service is not running")+"; nothing was sent.",target.BlockedNow);
        }
        catch(InvalidOperationException error)
        {
            // A refusal (a program Windows, Tailscale or Pathweft depend on, a program outside the allowed folders) changes nothing.
            if(client.LastError==error.Message&&error.InnerException==null)return new("Not applied","The network service refused the change: "+error.Message,target.BlockedNow);
            failure=error.Message;
        }
        // Read back whatever happened: a request that failed on the way may still have been applied.
        JsonElement? list;
        try{list=await client.RequestAsync("protect_list",null,CancellationToken.None);}
        catch(InvalidOperationException error){return new("Not confirmed",(failure!=null?failure+". ":"")+"Pathweft's rules could not be read back: "+error.Message+". Pathweft does not try again.",null);}
        if(list is not {} rules)return new("Not confirmed","The network service did not answer the read-back. Pathweft does not try again.",null);
        bool blocked=Blocked(rules,target.App,target.Dir);
        if(blocked==target.Block)return new("Confirmed",$"Read back from Pathweft's rules: {traffic} traffic for {target.Name} is {(blocked?"blocked":"allowed by Pathweft")}"+(blocked&&!target.ProtectOn?", kept until Protect is on.":"."),blocked);
        return new("Not confirmed",(failure??"The service answered, but the rule read back differs")+$". Read back: {(blocked?"blocked":"not blocked")}. Pathweft does not try again.",blocked);
    }
}
