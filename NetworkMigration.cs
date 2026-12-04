using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer;

// NET-24, NET-25: Protect's GlassWire rules card (preview of the plan, Move to Pathweft,
// the before/after check and Undo) and folder blocks. The service does the changes
// (protect_migrate_*, protect_folder); Pathweft sends them only from these controls.
internal sealed partial class PerformancePanel
{
    readonly Button protectMigrateButton=new(),protectFolderButton=new(),protectMigrateRun=new(),protectMigrateUndo=new();
    readonly Border protectMigration=new(){Visibility=Visibility.Collapsed,Padding=new(12,8,12,8),Margin=new(0,8,0,4),CornerRadius=new(6),BorderThickness=new(1)};
    readonly TextBlock protectMigrationText=new(){FontSize=12,TextWrapping=TextWrapping.Wrap},protectMigrationResult=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,0)};
    readonly TextBox protectMigrationDetails=new(){IsReadOnly=true,FontSize=12,MaxHeight=180,Margin=new(0,6,0,0),TextWrapping=TextWrapping.NoWrap,BorderThickness=new(0),Background=Brushes.Transparent};
    readonly StackPanel protectFolders=new(){Margin=new(0,8,0,0)};
    MigrationPlan protectPlan;
    long protectUndoStamp;
    bool protectMigrations;
    internal static TimeSpan MigrationPoll=TimeSpan.FromSeconds(1);
    internal static Func<bool> GlassWireRunning=()=>System.Diagnostics.Process.GetProcessesByName("GWCtlSrv").Length>0;
#if DEBUG
    internal MigrationPlan ProtectPlanForVerification=>protectPlan;
    internal bool ProtectMigrateShownForVerification=>protectMigrateButton.Visibility==Visibility.Visible;
    internal void ProtectOpenMigrationForVerification()=>OpenMigration();
    internal string ProtectMigrationTextForVerification=>protectMigrationText.Text+"\n"+protectMigrationDetails.Text;
    internal string ProtectMigrationResultForVerification=>protectMigrationResult.Text;
    internal bool ProtectUndoShownForVerification=>protectMigrateUndo.Visibility==Visibility.Visible;
    internal Task ProtectMigrateForVerification(){RunMigration();return protectChange;}
    internal Task ProtectUndoForVerification(){UndoMigration();return protectChange;}
    internal Task ProtectBlockFolderForVerification(string path,string dir){protectChange=BlockFolderAsync(path,dir);return protectChange;}
    internal Task ProtectRemoveFolderForVerification(string path){protectChange=RemoveFolderAsync(path);return protectChange;}
    internal int ProtectFoldersShownForVerification=>protectFolders.Children.Count;
#endif

    void BuildMigration(Panel bar,StackPanel cards)
    {
        NetworkToggle(protectMigrateButton,"GlassWire rules","Move GlassWire's firewall rules to Pathweft","");protectMigrateButton.Margin=new Thickness(0,0,6,6);
        protectMigrateButton.Visibility=Visibility.Collapsed;protectMigrateButton.Click+=(_,_)=>{if(protectMigration.Visibility==Visibility.Visible){protectMigration.Visibility=Visibility.Collapsed;protectMigrateButton.Tag=null;}else OpenMigration();};
        DockPanel.SetDock(protectMigrateButton,Dock.Right);bar.Children.Insert(bar.Children.Count-1,protectMigrateButton);
        NetworkToggle(protectFolderButton,"Block folder","Block every program in a folder","");protectFolderButton.Margin=new Thickness(0,0,6,6);
        var menu=new ContextMenu();
        foreach(var (label,dir) in new[]{("Block outgoing traffic of a folder's programs…","out"),("Block incoming traffic of a folder's programs…","in"),("Block both directions…","both")})
        {
            var item=new MenuItem{Header=label};item.Click+=(_,_)=>PickFolder(dir);menu.Items.Add(item);
        }
        protectFolderButton.ContextMenu=menu;protectFolderButton.Click+=(_,_)=>{menu.PlacementTarget=protectFolderButton;menu.IsOpen=true;};
        DockPanel.SetDock(protectFolderButton,Dock.Right);bar.Children.Insert(bar.Children.Count-1,protectFolderButton);
        protectMigration.SetResourceReference(Border.BackgroundProperty,"CardBackground");protectMigration.SetResourceReference(Border.BorderBrushProperty,"CardBorder");
        protectMigrationDetails.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");
        ScrollViewer.SetHorizontalScrollBarVisibility(protectMigrationDetails,ScrollBarVisibility.Auto);ScrollViewer.SetVerticalScrollBarVisibility(protectMigrationDetails,ScrollBarVisibility.Auto);
        AutomationProperties.SetName(protectMigrationDetails,"GlassWire migration plan");
        var stack=new StackPanel();
        stack.Children.Add(new TextBlock{Text="Move GlassWire's rules to Pathweft",FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,4)});
        stack.Children.Add(protectMigrationText);stack.Children.Add(protectMigrationDetails);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,8,0,0)};
        protectMigrateRun.Content="Move to Pathweft";protectMigrateRun.Padding=new Thickness(10,4,10,4);protectMigrateRun.SetResourceReference(StyleProperty,"AuxiliaryAction");
        AutomationProperties.SetName(protectMigrateRun,"Move GlassWire's rules to Pathweft");protectMigrateRun.Click+=(_,_)=>RunMigration();buttons.Children.Add(protectMigrateRun);
        protectMigrateUndo.Content="Undo the move";protectMigrateUndo.Padding=new Thickness(10,4,10,4);protectMigrateUndo.Margin=new Thickness(6,0,0,0);protectMigrateUndo.SetResourceReference(StyleProperty,"AuxiliaryAction");
        protectMigrateUndo.Visibility=Visibility.Collapsed;AutomationProperties.SetName(protectMigrateUndo,"Undo the GlassWire move");protectMigrateUndo.Click+=(_,_)=>UndoMigration();buttons.Children.Add(protectMigrateUndo);
        stack.Children.Add(buttons);
        protectMigrationResult.SetResourceReference(TextBlock.ForegroundProperty,"Muted");stack.Children.Add(protectMigrationResult);
        protectMigration.Child=stack;AutomationProperties.SetName(protectMigration,"GlassWire rules");
        cards.Children.Add(protectMigration);
    }

    // After protect_list: migrations known to the service, the button, the folder list.
    async Task LoadMigrationAsync(JsonElement? rules,CancellationToken token)
    {
        protectUndoStamp=0;protectMigrations=false;
        try
        {
            if(await networkClient.RequestAsync("protect_migrate_status",null,token) is {} status&&status.TryGetProperty("migrations",out var list)&&list.ValueKind==JsonValueKind.Array)
                foreach(var m in list.EnumerateArray())
                {
                    protectMigrations=true;
                    if(protectUndoStamp==0&&m.TryGetProperty("undo_available",out var u)&&u.ValueKind==JsonValueKind.True)protectUndoStamp=NetworkTraffic.Long(m,"stamp");
                }
        }
        catch(InvalidOperationException){}
        bool glassWire=protectFirewall.Rules.Any(FirewallMigration.IsGlassWire);
        protectMigrateButton.Visibility=glassWire||protectMigrations?Visibility.Visible:Visibility.Collapsed;
        protectMigrateUndo.Visibility=protectUndoStamp>0?Visibility.Visible:Visibility.Collapsed;
        protectFolders.Children.Clear();
        if(rules is {} r&&r.TryGetProperty("folders",out var folders)&&folders.ValueKind==JsonValueKind.Array)
            foreach(var f in folders.EnumerateArray())
            {
                string path=f.GetProperty("path").GetString(),dir=f.GetProperty("dir").GetString();long count=NetworkTraffic.Long(f,"rules");
                var row=new DockPanel{Margin=new Thickness(0,2,0,2)};
                var remove=new Button{Content="Remove",Padding=new Thickness(10,2,10,2),Margin=new Thickness(8,0,0,0)};remove.SetResourceReference(StyleProperty,"AuxiliaryAction");
                AutomationProperties.SetName(remove,"Remove the folder block on "+path);remove.Click+=(_,_)=>{if(!protectBusy)protectChange=RemoveFolderAsync(path);};
                DockPanel.SetDock(remove,Dock.Right);row.Children.Add(remove);
                row.Children.Add(new TextBlock{Text=$"Folder block: {path} - {DirText(dir)}, {count:N0} program rule{(count==1?"":"s")}",FontSize=12,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis});
                protectFolders.Children.Add(row);
            }
    }

    static string DirText(string dir)=>dir switch{"in"=>"incoming blocked","out"=>"outgoing blocked",_=>"both directions blocked"};

    void OpenMigration()
    {
        protectPlan=FirewallMigration.Plan(protectFirewall);
        protectMigrationText.Text=protectPlan.Summary()
            +" Pathweft keeps a backup of the whole firewall policy and of every rule it removes; Undo the move puts GlassWire's rules back."
            +(GlassWireRunning()?" GlassWire is running: its service may add its rules again, so turn off GlassWire's firewall or uninstall it after the move.":"");
        protectMigrationDetails.Text=protectPlan.Details();
        protectMigrationDetails.Visibility=protectMigrationDetails.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        protectMigrateRun.IsEnabled=protectPlan.Removes.Length>0;
        protectMigration.Visibility=Visibility.Visible;protectMigrateButton.Tag="on";
    }

    void RunMigration()
    {
        if(protectBusy)return;
        protectChange=RunMigrationAsync();
    }

    async Task RunMigrationAsync()
    {
        protectBusy=true;protectMigrateRun.IsEnabled=protectMigrateUndo.IsEnabled=false;
        try
        {
            protectMigrationResult.Text="Reading Windows Firewall rules…";
            var before=await Task.Run(()=>FirewallState.Source());
            var plan=protectPlan=FirewallMigration.Plan(before);
            if(plan.Removes.Length==0){protectMigrationResult.Text="There are no GlassWire rules to move.";return;}
            const int CreateChunk=100,RemoveChunk=400;
            int chunks=Math.Max((plan.Creates.Length+CreateChunk-1)/CreateChunk,(plan.Removes.Length+RemoveChunk-1)/RemoveChunk);
            for(int i=0;i<chunks;i++)
            {
                var creates=plan.Creates.Skip(i*CreateChunk).Take(CreateChunk).Select(c=>new{path=c.Path,dir=c.Dir,action=c.Action,profiles=c.Profiles}).ToArray();
                var removes=plan.Removes.Skip(i*RemoveChunk).Take(RemoveChunk).ToArray();
                if(await networkClient.RequestAsync("protect_migrate_stage",new{reset=i==0,creates,removes},CancellationToken.None)==null){protectMigrationResult.Text=networkClient.LastError??"The network monitor service is not running.";return;}
            }
            var started=await networkClient.RequestAsync("protect_migrate_start",null,CancellationToken.None);
            if(started==null){protectMigrationResult.Text=networkClient.LastError??"The network monitor service is not running.";return;}
            long stamp=NetworkTraffic.Long(started.Value,"stamp");
            protectMigrationResult.Text=$"Moving {plan.Removes.Length:N0} GlassWire rules; this can take a few minutes…";
            var job=await WaitMigrationAsync(stamp);
            var result=job.TryGetProperty("result",out var rr)?rr:default;
            long removed=result.ValueKind==JsonValueKind.Object?NetworkTraffic.Long(result,"removed"):0;
            int created=result.ValueKind==JsonValueKind.Object&&result.TryGetProperty("created",out var cr)&&cr.ValueKind==JsonValueKind.Array?cr.GetArrayLength():0;
            string error=result.ValueKind==JsonValueKind.Object&&result.TryGetProperty("error",out var e)&&e.ValueKind==JsonValueKind.String?e.GetString():null;
            var after=await Task.Run(()=>FirewallState.Source());
            var (differences,remaining)=FirewallMigration.Verify(plan,after);
            string check=differences.Length==0&&remaining==0
                ?$"Check: identical. All {plan.Before.Count:N0} program, direction and network outcomes GlassWire's rules touched are the same as before."
                :$"Check: {differences.Length:N0} outcome{(differences.Length==1?"":"s")} changed"+(differences.Length>0?" ("+string.Join("; ",differences.Take(5))+(differences.Length>5?$"; {differences.Length-5} more":"")+")":"")
                    +(remaining>0?$"; {remaining:N0} GlassWire rule{(remaining==1?" is":"s are")} still there":"")+".";
            protectMigrationResult.Text=(job.GetProperty("state").GetString()=="done"?$"Moved: {removed:N0} GlassWire rules removed, {created:N0} Pathweft rules created. ":$"The move did not finish: {error??"see the service log"}. {removed:N0} GlassWire rules removed, {created:N0} Pathweft rules created. ")
                +check+(removed>0?" Undo the move puts GlassWire's rules back.":"")
                +(GlassWireRunning()?" GlassWire is still running and may add its rules again.":"");
        }
        catch(InvalidOperationException error){protectMigrationResult.Text=error.Message;}
        finally{protectBusy=false;protectMigrateRun.IsEnabled=protectMigrateUndo.IsEnabled=true;}
        string said=protectMigrationResult.Text;
        await ReloadProtectKeepingStatus();
        protectMigrationResult.Text=said;
    }

    async Task<JsonElement> WaitMigrationAsync(long stamp)
    {
        while(!disposed)
        {
            await Task.Delay(MigrationPoll);
            if(await networkClient.RequestAsync("protect_migrate_status",null,CancellationToken.None) is {} status&&status.TryGetProperty("job",out var job)
                &&NetworkTraffic.Long(job,"stamp")==stamp&&job.GetProperty("state").GetString() is "done" or "failed")
                return job;
        }
        throw new InvalidOperationException("Pathweft closed before the move finished; the service completes it.");
    }

    void UndoMigration()
    {
        if(protectBusy||protectUndoStamp==0)return;
        protectChange=UndoMigrationAsync();
    }

    async Task UndoMigrationAsync()
    {
        protectBusy=true;protectMigrateRun.IsEnabled=protectMigrateUndo.IsEnabled=false;
        try
        {
            long stamp=protectUndoStamp;
            protectMigrationResult.Text="Putting GlassWire's rules back…";
            if(await networkClient.RequestAsync("protect_migrate_undo",new{stamp},CancellationToken.None)==null){protectMigrationResult.Text=networkClient.LastError??"The network monitor service is not running.";return;}
            var job=await WaitMigrationAsync(stamp);
            var result=job.GetProperty("result");
            protectMigrationResult.Text=job.GetProperty("state").GetString()=="done"
                ?$"Undone: {NetworkTraffic.Long(result,"restored"):N0} GlassWire rules restored, {NetworkTraffic.Long(result,"removed"):N0} Pathweft rules from the move removed."
                :"The undo did not finish: "+(result.TryGetProperty("error",out var e)&&e.ValueKind==JsonValueKind.String?e.GetString():"see the service log");
        }
        catch(InvalidOperationException error){protectMigrationResult.Text=error.Message;}
        finally{protectBusy=false;protectMigrateRun.IsEnabled=protectMigrateUndo.IsEnabled=true;}
        string said=protectMigrationResult.Text;
        await ReloadProtectKeepingStatus();
        protectMigrationResult.Text=said;
    }

    void PickFolder(string dir)
    {
        if(protectBusy)return;
        var pick=new Microsoft.Win32.OpenFolderDialog{Title=dir=="in"?"Block incoming traffic of every program in":dir=="out"?"Block outgoing traffic of every program in":"Block all traffic of every program in"};
        if(pick.ShowDialog(Window.GetWindow(this))!=true)return;
        protectChange=BlockFolderAsync(pick.FolderName,dir);
    }

    async Task BlockFolderAsync(string path,string dir)
    {
        protectBusy=true;
        try
        {
            var answer=await networkClient.RequestAsync("protect_folder",new{path,dir,block=true},CancellationToken.None);
            protectStatus.Text=answer==null?(networkClient.LastError??"The network monitor service is not running.")
                :$"{path}: {DirText(dir)} for every program in it. The service adds a rule per program now and checks the folder for new programs every 10 minutes.";
        }
        catch(InvalidOperationException error){protectStatus.Text=$"{path}: {error.Message}";return;}
        finally{protectBusy=false;}
        await ReloadProtectKeepingStatus();
    }

    async Task RemoveFolderAsync(string path)
    {
        protectBusy=true;
        try
        {
            var answer=await networkClient.RequestAsync("protect_folder",new{path,block=false},CancellationToken.None);
            protectStatus.Text=answer==null?(networkClient.LastError??"The network monitor service is not running."):$"{path}: folder block removed ({NetworkTraffic.Long(answer.Value,"removed"):N0} rules deleted).";
        }
        catch(InvalidOperationException error){protectStatus.Text=$"{path}: {error.Message}";return;}
        finally{protectBusy=false;}
        await ReloadProtectKeepingStatus();
    }
}

/// <summary>A Pathweft rule outside the per-app table: kept from GlassWire or from a folder block.</summary>
public sealed record ProtectExtra(string Rule,string Origin,string Action,int Profiles)
{
    public bool Block=>Action=="block";
    public bool Migration=>Origin.StartsWith("migration:",StringComparison.Ordinal);
}
