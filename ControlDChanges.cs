using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;

namespace FileExplorer;

// CTRLD-07: what a review shows: the endpoint's profile, the endpoints using it, the domain's current rule
// (null when the profile has none) and the profile's rule folders, all read from Control D just before.
internal sealed record ControlDReview(string Endpoint,string Host,string Profile,string ProfileName,string[] Endpoints,ControlDRule Current,ControlDFolder[] Folders);

// CTRLD-07: changes from the log. Each change is reviewed (Pathweft reads the profile again), applied only on
// Apply after the rule is read once more and found unchanged since the review, then read back. Nothing is retried.
internal static class ControlDChanges
{
    // Set in controld.db after Control D refused a change because the token can only read; a newly saved token clears it.
    internal const string WriteDenied="write.denied";
    internal sealed record Outcome(string State,string Detail,ControlDRule After)
    {
        internal bool Confirmed=>State=="Confirmed";
        internal string Tone=>State switch{"Confirmed"=>"NetworkAllowed","Write token needed" or "Not applied"=>"TransferWarn",_=>"RiskHigh"};
    }

    internal static bool WriteNeeded()
    {
        try{using var store=ControlDStore.OpenExisting();return store?.Status(WriteDenied)!=null;}
        catch(Exception error)when(error is SqliteException or IOException or UnauthorizedAccessException){return false;}
    }

    internal static async Task<ControlDReview> Review(string endpoint,string host,CancellationToken cancel)
    {
        var token=ControlDApi.Token()??throw new ControlDException("no-token","No Control D token is saved");
        host=(host??"").Trim().TrimEnd('.').ToLowerInvariant();
        if(!ControlDApi.ValidHost(host))throw new ControlDException("invalid","Control D rules take domain names; this one cannot have a rule");
        var (profile,name,endpoints)=await ControlDApi.ProfileOf(token,endpoint,cancel);
        var rules=await ControlDApi.Rules(token,profile,cancel);
        var folders=await ControlDApi.Folders(token,profile,cancel);
        return new(endpoint,host,profile,name,endpoints,rules.FirstOrDefault(r=>r.Host==host),folders);
    }

    // The state of a rule as a chip: its text and tone.
    internal static (string Text,string Tone) State(ControlDRule rule)=>rule==null?("No rule","Muted"):rule.Status==0?("Rule off","Muted"):rule.Do switch
    {
        0=>("Blocked","RiskHigh"),1=>("Allowed (bypass)","NetworkAllowed"),2=>("Spoofed","Accent"),3=>("Redirected","Accent"),_=>("Rule "+rule.Do,"Muted"),
    };

    // The rule a Block or Allow asks for: the current rule (folder and comment kept), switched on with that action;
    // Remove asks for none.
    internal static ControlDRule Wanted(ControlDReview review,string kind,ControlDRule proposed=null)=>kind switch
    {
        "block"=>(review.Current??proposed??new(review.Host,0,1,null,""))with{Do=0,Status=1},
        "allow"=>(review.Current??proposed??new(review.Host,1,1,null,""))with{Do=1,Status=1},
        "remove"=>review.Current,
        // CTRLD-06: the Policy view's Rules switch a rule off or on and keep the rest.
        "on"=>review.Current==null?null:review.Current with{Status=1},
        "off"=>review.Current==null?null:review.Current with{Status=0},
        _=>proposed,
    };

    internal static async Task<Outcome> Apply(ControlDReview review,ControlDRule wanted,bool remove,CancellationToken cancel)
    {
        var token=ControlDApi.Token();
        if(token==null)return new("Not applied","No Control D token is saved",review.Current);
        ControlDRule now;
        try{now=(await ControlDApi.Rules(token,review.Profile,cancel)).FirstOrDefault(r=>r.Host==review.Host);}
        catch(ControlDException error){return new("Not applied","Control D could not be read before the change: "+error.Message,review.Current);}
        if(now!=review.Current)return new("Not applied",$"The rule for {review.Host} changed at Control D since the review ({State(review.Current).Text} → {State(now).Text}). Review it again.",now);
        string failure=null;
        try{await ControlDApi.WriteRule(token,review.Profile,wanted,review.Current!=null,remove,cancel);}
        catch(ControlDException error)
        {
            if(error.State=="write-denied")
            {
                try{using var store=ControlDStore.Open();store.SetStatus(WriteDenied,"1");}
                catch(Exception again)when(again is SqliteException or IOException or UnauthorizedAccessException){}
                return new("Write token needed",error.Message+". Save a Write token in Settings › Services › Control D.",review.Current);
            }
            failure=error.Message;
        }
        // Read back whatever happened: a request that failed on the way may still have been applied.
        ControlDRule after;
        try{after=(await ControlDApi.Rules(token,review.Profile,cancel)).FirstOrDefault(r=>r.Host==review.Host);}
        catch(ControlDException error){return new("Not confirmed",(failure!=null?failure+". ":"")+"Control D could not be read back: "+error.Message+". Pathweft does not try again.",null);}
        if(remove?after==null:after==wanted)return new("Confirmed",$"Read back from Control D: {review.Host} {(remove?"has no rule":State(after).Text.ToLowerInvariant())} in {review.ProfileName}.",after);
        return new("Not confirmed",(failure??"Control D accepted the change, but the rule read back differs")+$". Read back: {State(after).Text}. Pathweft does not try again.",after);
    }
}

// CTRLD-07: the review before a change: the profile and the endpoints using it, the domain's rule now and after the
// change as chips, and for Edit the action, on/off, folder and comment. Apply writes it and shows the result read back.
internal sealed class ControlDChangeWindow : Window
{
    readonly ControlDReview review;readonly string kind;
    readonly StackPanel list=new(),result=new();
    readonly RadioButton blockChoice=new(){Content="Block",Margin=new(0,0,14,0),GroupName="controld-action"},allowChoice=new(){Content="Allow (bypass)",GroupName="controld-action"};
    readonly CheckBox on=new(){Content="Rule on",Margin=new(0,8,0,0)};
    readonly ComboBox folder=new(){MinWidth=220,MinHeight=30,Margin=new(0,8,0,0),HorizontalAlignment=HorizontalAlignment.Left};
    readonly TextBox comment=new(){MaxLength=64,MinHeight=30,Margin=new(0,8,0,0)};
    readonly Button apply=new(){Content="Apply",MinHeight=34,MinWidth=110,Margin=new(0,0,8,0)},cancel=new(){Content="Cancel",MinHeight=34,MinWidth=92,IsCancel=true,IsDefault=true};
    Border notice;
    internal ControlDChanges.Outcome Outcome{get;private set;}
    internal Task Applying{get;private set;}=Task.CompletedTask;
#if DEBUG
    internal static Func<ControlDChangeWindow,Task> ShownForVerification;
    internal string[] RowsForVerification=>MaintenanceDialogParts.Rows(list);
    internal bool ApplyEnabledForVerification=>apply.IsEnabled&&apply.Visibility==Visibility.Visible;
    internal string NoticeForVerification=>notice==null?"":AutomationProperties.GetName(notice);
    internal string[] FoldersForVerification=>folder.Items.Cast<object>().Select(f=>f.ToString()).ToArray();
    internal void EditForVerification(int does,bool enabled,int? group,string text)
    {
        (does==0?blockChoice:allowChoice).IsChecked=true;on.IsChecked=enabled;comment.Text=text;
        folder.SelectedItem=folder.Items.Cast<object>().FirstOrDefault(f=>f is ControlDFolder d?d.Id==group:group==null);
    }
    internal Task ApplyForVerification(){ApplyNow();return Applying;}
#endif

    // MCP-11: an agent's request comes with the agent's proposed rule for Edit and says who asked; it closes unanswered
    // (Outcome null, Declined) when the request is cancelled or after McpReview.Wait.
    internal static async Task<ControlDChanges.Outcome> Ask(Window owner,ControlDReview review,string kind,ControlDRule proposed=null,string origin=null,CancellationToken cancel=default)
    {
        var window=new ControlDChangeWindow(owner,review,kind,proposed,origin);
#if DEBUG
        if(ShownForVerification!=null){await ShownForVerification(window);await window.Applying;return window.Outcome;}
#endif
        using var closing=cancel.Register(()=>window.Dispatcher.BeginInvoke(()=>{if(window.Applying.IsCompleted&&window.IsVisible)window.Close();}));
        window.ShowDialog();
        await window.Applying;
        return window.Outcome;
    }

    ControlDChangeWindow(Window owner,ControlDReview review,string kind,ControlDRule proposed=null,string origin=null)
    {
        this.review=review;this.kind=kind;
        Owner=owner;Title="Control D — Pathweft";Width=540;MinWidth=380;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;
        // MCP-11: without an owner (the MCP server) the review is its own window in the taskbar, on top until answered.
        WindowStartupLocation=owner==null?WindowStartupLocation.CenterScreen:WindowStartupLocation.CenterOwner;ShowInTaskbar=owner==null;Topmost=owner==null;
        var body=new StackPanel();var surface=new Border{Background=MainWindow.Tint(),Padding=new(20),Child=body};Content=surface;
        string host=review.Host;
        body.Children.Add(new TextBlock{Text=kind switch{"block"=>$"Block {host}?","allow"=>$"Allow {host}?","remove"=>$"Remove the rule for {host}?",_=>$"Edit the rule for {host}"},
            FontSize=18,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,8)});
        if(origin!=null)body.Children.Add(McpReview.Origin(origin));
        body.Children.Add(list);
        var current=review.Current;
        if(kind=="edit")
        {
            var edit=new StackPanel{Margin=new(0,6,0,0)};
            var choice=new StackPanel{Orientation=Orientation.Horizontal,Children={blockChoice,allowChoice}};AutomationProperties.SetName(choice,"Action");edit.Children.Add(choice);
            (current?.Do==1?allowChoice:blockChoice).IsChecked=true;on.IsChecked=current==null||current.Status!=0;edit.Children.Add(on);
            folder.Items.Add("No folder");foreach(var f in review.Folders)folder.Items.Add(f);
            folder.SelectedItem=folder.Items.Cast<object>().FirstOrDefault(f=>f is ControlDFolder d&&d.Id==current?.Group)??folder.Items[0];
            folder.Visibility=review.Folders.Length>0?Visibility.Visible:Visibility.Collapsed;AutomationProperties.SetName(folder,"Folder");folder.ToolTip="The rule folder in the profile";edit.Children.Add(folder);
            comment.Text=current?.Comment??"";comment.ToolTip="Comment, at most 64 characters";
            if(proposed!=null)
            {
                (proposed.Do==1?allowChoice:blockChoice).IsChecked=true;on.IsChecked=proposed.Status!=0;comment.Text=proposed.Comment??"";
                folder.SelectedItem=folder.Items.Cast<object>().FirstOrDefault(f=>f is ControlDFolder d?d.Id==proposed.Group:proposed.Group==null)??folder.SelectedItem;
            }AutomationProperties.SetName(comment,"Comment");edit.Children.Add(comment);
            // The dialog's inputs in the app's dark field styles, like the Control D tab's own filter and pickers.
            foreach(var radio in new[]{blockChoice,allowChoice})radio.SetResourceReference(ForegroundProperty,"Palette.E8EEF6");
            folder.SetResourceReference(StyleProperty,"PreviewClipCombo");
            comment.SetResourceReference(StyleProperty,"AuxiliaryText");comment.Tag="Comment (optional)";
            foreach(var radio in new[]{blockChoice,allowChoice})radio.Checked+=(_,_)=>Refresh();
            on.Checked+=(_,_)=>Refresh();on.Unchecked+=(_,_)=>Refresh();folder.SelectionChanged+=(_,_)=>Refresh();comment.TextChanged+=(_,_)=>Refresh();
            body.Children.Add(edit);
        }
        body.Children.Add(result);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,18,0,0)};
        apply.Style=cancel.Style=(owner?.TryFindResource("JobAction")??Application.Current?.TryFindResource("JobAction")) as Style;
        apply.Click+=(_,_)=>ApplyNow();cancel.Click+=(_,_)=>Close();
        buttons.Children.Add(apply);buttons.Children.Add(cancel);body.Children.Add(buttons);
        Refresh();
        AuxiliaryWindows.Prepare(this,surface);
        Loaded+=(_,_)=>cancel.Focus();
        Closing+=(_,e)=>{if(!Applying.IsCompleted)e.Cancel=true;};
    }

    ControlDRule Wanted()
    {
        return kind=="edit"?new(review.Host,allowChoice.IsChecked==true?1:0,on.IsChecked==true?1:0,(folder.SelectedItem as ControlDFolder)?.Id,comment.Text.Trim())
            :ControlDChanges.Wanted(review,kind);
    }

    // The rows (profile, change) and whether Apply can run, after every edit.
    void Refresh()
    {
        list.Children.Clear();
        int users=review.Endpoints.Length;
        list.Children.Add(MaintenanceDialogParts.Row(review.ProfileName,"Used by "+string.Join(", ",review.Endpoints),"Profile "+review.ProfileName,
            MaintenanceDialogParts.Pill("Profile","Muted"),MaintenanceDialogParts.Pill(users==1?"1 endpoint":$"{users} endpoints","Accent")));
        var current=review.Current;var wanted=Wanted();
        var (nowText,nowTone)=ControlDChanges.State(current);var (afterText,afterTone)=kind=="remove"?ControlDChanges.State(null):ControlDChanges.State(wanted);
        string Folder(ControlDRule r)=>(r?.Group is {} g)?review.Folders.FirstOrDefault(f=>f.Id==g)?.Name??$"Folder {g}":null;
        var chips=new List<Border>{MaintenanceDialogParts.Pill(nowText,nowTone),MaintenanceDialogParts.Pill("→","Muted"),MaintenanceDialogParts.Pill(afterText,afterTone)};
        if(kind!="remove"&&Folder(wanted) is {} name)chips.Add(MaintenanceDialogParts.Pill(name,"Muted"));
        string detail=current==null?"No custom rule for this domain in the profile yet":(Folder(current) is {} inFolder)?"In the folder "+inFolder+(current.Comment is {Length:>0}?" · "+current.Comment:""):current.Comment;
        list.Children.Add(MaintenanceDialogParts.Row(review.Host,detail,$"{review.Host}: {nowText} → {afterText}",[..chips]));
        string blocked=current is {Do:2 or 3}?"This rule spoofs or redirects; Pathweft changes only Block and Allow rules. Change it in Control D."
            :kind=="remove"&&current==null?"The profile has no rule for this domain to remove."
            :kind!="remove"&&wanted==current?"Nothing to change: the rule is already like this.":null;
        if(notice!=null){result.Children.Remove(notice);notice=null;}
        if(blocked!=null&&Outcome==null){notice=MaintenanceDialogParts.Callout(blocked,"TransferWarn");result.Children.Add(notice);}
        apply.IsEnabled=blocked==null&&Outcome==null&&Applying.IsCompleted;
    }

    void ApplyNow()
    {
        if(!apply.IsEnabled||Outcome!=null)return;
        Applying=ApplyAsync();
    }

    async Task ApplyAsync()
    {
        apply.IsEnabled=false;blockChoice.IsEnabled=allowChoice.IsEnabled=on.IsEnabled=folder.IsEnabled=comment.IsEnabled=false;
        var working=MaintenanceDialogParts.Callout("Applying at Control D, then reading it back…","Muted");result.Children.Add(working);
        var outcome=await ControlDChanges.Apply(review,Wanted(),kind=="remove",CancellationToken.None);
        result.Children.Remove(working);
        Outcome=outcome;
        notice=MaintenanceDialogParts.Callout(outcome.State+": "+outcome.Detail,outcome.Tone);result.Children.Add(notice);
        apply.Visibility=Visibility.Collapsed;cancel.Content="Close";
    }
}
