using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace FileExplorer;

// NET-24, NET-25: Protect's GlassWire rules card (preview of the plan, Move to Pathweft,
// the before/after check and Undo) and folder blocks. The service does the changes
// (protect_migrate_*, protect_folder); Pathweft sends them only from these controls.
// NET-61: the card offers the rules a move left out, from the move's backup (protect_migrate_backup), and adds them
// (protect_migrate_repair). NET-62: the card reads as a dialog: title and close, figures, a grouped table, a filled
// primary button and outlined secondary ones.
public sealed record MigrationRow(string Section,string Program,string Path,string Direction,string Networks,string Reason);

internal sealed partial class PerformancePanel
{
    readonly Button protectMigrateButton=new(),protectFolderButton=new(),protectMigrateRun=new(),protectMigrateUndo=new(),protectMigrateCancel=new(),protectRepairButton=new();
    readonly Border protectMigration=new(){Visibility=Visibility.Collapsed,Padding=new(16,12,16,12),Margin=new(0,8,0,8),CornerRadius=new(8),BorderThickness=new(1)};
    readonly TextBlock protectMigrationText=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,8)},protectMigrationWarning=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,8)},
        protectMigrationResult=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,0)},protectRepairText=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    readonly Grid protectMigrationFigures=new(){Margin=new(0,0,0,10)};
    readonly ListView protectMigrationTable=new(){MaxHeight=260,Margin=new(0,0,0,4),BorderThickness=new(0),Background=Brushes.Transparent};
    readonly Border protectRepair=new(){Visibility=Visibility.Collapsed,Padding=new(12,8,8,8),Margin=new(0,0,0,10),CornerRadius=new(6),BorderThickness=new(1)};
    readonly StackPanel protectFolders=new(){Margin=new(0,8,0,0)};
    MigrationPlan protectPlan;
    MigrationCreate[] protectLeftOut=[];
    Task protectRepairLoad=Task.CompletedTask;
    long protectUndoStamp;
    bool protectMigrations;
    internal static TimeSpan MigrationPoll=TimeSpan.FromSeconds(1);
    internal static Func<bool> GlassWireRunning=()=>System.Diagnostics.Process.GetProcessesByName("GWCtlSrv").Length>0;
#if DEBUG
    internal MigrationPlan ProtectPlanForVerification=>protectPlan;
    internal bool ProtectMigrateShownForVerification=>protectMigrateButton.Visibility==Visibility.Visible;
    internal void ProtectOpenMigrationForVerification()=>OpenMigration();
    // The card as shown: intro, warning, the figures and the table rows.
    internal string ProtectMigrationTextForVerification=>string.Join("\n",new[]{protectMigrationText.Text,protectMigrationWarning.Visibility==Visibility.Visible?protectMigrationWarning.Text:""}
        .Concat(protectMigrationFigures.Children.OfType<TextBlock>().Where(t=>Grid.GetColumn(t)%2==0).Select(t=>t.Text+": "+protectMigrationFigures.Children.OfType<TextBlock>().First(v=>Grid.GetRow(v)==Grid.GetRow(t)&&Grid.GetColumn(v)==Grid.GetColumn(t)+1).Text))
        .Concat((protectMigrationTable.ItemsSource as ListCollectionView)?.Groups?.OfType<CollectionViewGroup>().SelectMany(g=>g.Items.OfType<MigrationRow>().Select(r=>$"{g.Name} | {r.Program} | {r.Direction} | {r.Networks} | {r.Reason}"))??[])
        .Append(protectMigrateUndo.Visibility==Visibility.Visible||protectMigrationText.Text.Contains("Undo the move")?"Undo the move":""));
    internal string ProtectMigrationButtonsForVerification=>string.Join(", ",new[]{protectMigrateRun,protectMigrateCancel}.Where(b=>b.Visibility==Visibility.Visible).Select(b=>$"{b.Content}:{(b.Style==TryFindResource("DialogPrimary")?"DialogPrimary":b.Style==TryFindResource("DialogSecondary")?"DialogSecondary":"other")}"));
    internal int ProtectMigrationTableForVerification=>protectMigrationTable.Items.Count;
    internal string ProtectMigrationResultForVerification=>protectMigrationResult.Text;
    internal bool ProtectUndoShownForVerification=>protectMigrateUndo.Visibility==Visibility.Visible;
    internal Task ProtectRepairLoadForVerification=>protectRepairLoad;
    internal string ProtectRepairTextForVerification=>protectRepairText.Text;
    internal bool ProtectRepairShownForVerification=>protectRepair.Visibility==Visibility.Visible;
    internal Task ProtectRepairForVerification(){RepairMigration();return protectChange;}
    internal Task ProtectMigrateForVerification(){RunMigration();return protectChange;}
    internal Task ProtectUndoForVerification(){UndoMigration();return protectChange;}
    internal Task ProtectBlockFolderForVerification(string path,string dir){protectChange=BlockFolderAsync(path,dir);return protectChange;}
    internal Task ProtectRemoveFolderForVerification(string path){protectChange=RemoveFolderAsync(path);return protectChange;}
    internal int ProtectFoldersShownForVerification=>protectFolders.Children.Count;
#endif

    void BuildMigration(Panel bar,StackPanel cards)
    {
        NetworkToggle(protectMigrateButton,"GlassWire rules","Move GlassWire's firewall rules to Pathweft","");protectMigrateButton.Margin=new Thickness(0,0,6,6);
        protectMigrateButton.Visibility=Visibility.Collapsed;protectMigrateButton.Click+=(_,_)=>{if(protectMigration.Visibility==Visibility.Visible)CloseMigration();else OpenMigration();};
        // NET-50: GlassWire rules and Block folder are items of Protect's Rules menu; their buttons stay out of the bar.
        NetworkToggle(protectFolderButton,"Block folder","Block every program in a folder","");protectFolderButton.Margin=new Thickness(0,0,6,6);
        var menu=new ContextMenu();
        foreach(var (label,dir) in new[]{("Block outgoing traffic of a folder's programs…","out"),("Block incoming traffic of a folder's programs…","in"),("Block both directions…","both")})
        {
            var item=new MenuItem{Header=label};item.Click+=(_,_)=>PickFolder(dir);menu.Items.Add(item);
        }
        protectFolderButton.ContextMenu=menu;protectFolderButton.Click+=(_,_)=>{menu.PlacementTarget=protectFolderButton;menu.IsOpen=true;};
        protectMigration.SetResourceReference(Border.BackgroundProperty,"CardBackground");protectMigration.SetResourceReference(Border.BorderBrushProperty,"CardBorder");
        var stack=new StackPanel();
        // Title row with a close button, as a dialog's caption.
        var title=new DockPanel{Margin=new Thickness(0,0,0,6)};
        var close=new Button{Content=new TextBlock{Text="\uE711",FontFamily=new FontFamily("Segoe Fluent Icons"),FontSize=11},Padding=new Thickness(8,4,8,4),ToolTip="Close"};
        close.SetResourceReference(StyleProperty,"Ghost");AutomationProperties.SetName(close,"Close the GlassWire rules card");close.Click+=(_,_)=>CloseMigration();
        DockPanel.SetDock(close,Dock.Right);title.Children.Add(close);
        title.Children.Add(new TextBlock{Text="Move GlassWire's rules to Pathweft",FontSize=14,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
        stack.Children.Add(title);
        protectMigrationText.SetResourceReference(TextBlock.ForegroundProperty,"Muted");stack.Children.Add(protectMigrationText);
        protectMigrationWarning.SetResourceReference(TextBlock.ForegroundProperty,"RiskHigh");stack.Children.Add(protectMigrationWarning);
        // NET-61: the rules the last move left out, with their Add button.
        protectRepair.SetResourceReference(Border.BackgroundProperty,"AccentSoft");protectRepair.SetResourceReference(Border.BorderBrushProperty,"AccentEdge");
        var repairRow=new DockPanel();
        protectRepairButton.Content="Add it";protectRepairButton.Margin=new Thickness(12,0,0,0);protectRepairButton.VerticalAlignment=VerticalAlignment.Center;protectRepairButton.SetResourceReference(StyleProperty,"DialogPrimary");
        AutomationProperties.SetName(protectRepairButton,"Add the rules missing from the last move");protectRepairButton.Click+=(_,_)=>RepairMigration();
        DockPanel.SetDock(protectRepairButton,Dock.Right);repairRow.Children.Add(protectRepairButton);
        protectRepairText.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");repairRow.Children.Add(protectRepairText);
        protectRepair.Child=repairRow;AutomationProperties.SetName(protectRepair,"Rules missing from the last move");stack.Children.Add(protectRepair);
        // Figures: label and value pairs in two columns.
        foreach(var width in new[]{new GridLength(1,GridUnitType.Auto),new GridLength(1,GridUnitType.Star),new GridLength(1,GridUnitType.Auto),new GridLength(1,GridUnitType.Star)})
            protectMigrationFigures.ColumnDefinitions.Add(new ColumnDefinition{Width=width});
        stack.Children.Add(protectMigrationFigures);
        // The plan's rules, grouped by what happens to them (NetworkScanner's GridView, Protect's group headers).
        protectMigrationTable.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(protectMigrationTable,"GlassWire migration plan");
        VirtualizingPanel.SetIsVirtualizingWhenGrouping(protectMigrationTable,true);protectMigrationTable.GroupStyle.Add(new GroupStyle{ContainerStyle=ProtectGroupStyle()});
        var rowStyle=new Style(typeof(ListViewItem)){BasedOn=Application.Current?.TryFindResource(typeof(ListViewItem)) as Style};
        rowStyle.Setters.Add(new Setter(ToolTipProperty,new Binding(nameof(MigrationRow.Path))));
        rowStyle.Setters.Add(new Setter(AutomationProperties.NameProperty,new MultiBinding{StringFormat="{0}, {1}, {2}, {3}",Bindings={new Binding(nameof(MigrationRow.Program)),new Binding(nameof(MigrationRow.Direction)),new Binding(nameof(MigrationRow.Networks)),new Binding(nameof(MigrationRow.Reason))}}));
        protectMigrationTable.ItemContainerStyle=rowStyle;
        var view=new GridView{AllowsColumnReorder=false};
        view.Columns.Add(new GridViewColumn{Header="Program",DisplayMemberBinding=new Binding(nameof(MigrationRow.Program)),Width=240});
        view.Columns.Add(new GridViewColumn{Header="Direction",DisplayMemberBinding=new Binding(nameof(MigrationRow.Direction)),Width=90});
        view.Columns.Add(new GridViewColumn{Header="Networks",DisplayMemberBinding=new Binding(nameof(MigrationRow.Networks)),Width=150});
        view.Columns.Add(new GridViewColumn{Header="Reason",DisplayMemberBinding=new Binding(nameof(MigrationRow.Reason)),Width=520});
        protectMigrationTable.View=view;stack.Children.Add(protectMigrationTable);
        // Footer: Undo at the left; the primary Move to Pathweft and Cancel at the right.
        var footer=new DockPanel{Margin=new Thickness(0,10,0,0),LastChildFill=false};
        protectMigrateUndo.Content="Undo the move";protectMigrateUndo.SetResourceReference(StyleProperty,"DialogSecondary");
        protectMigrateUndo.Visibility=Visibility.Collapsed;AutomationProperties.SetName(protectMigrateUndo,"Undo the GlassWire move");protectMigrateUndo.Click+=(_,_)=>UndoMigration();
        DockPanel.SetDock(protectMigrateUndo,Dock.Left);footer.Children.Add(protectMigrateUndo);
        protectMigrateCancel.Content="Cancel";protectMigrateCancel.Margin=new Thickness(8,0,0,0);protectMigrateCancel.SetResourceReference(StyleProperty,"DialogSecondary");
        AutomationProperties.SetName(protectMigrateCancel,"Close without moving");protectMigrateCancel.Click+=(_,_)=>CloseMigration();
        DockPanel.SetDock(protectMigrateCancel,Dock.Right);footer.Children.Add(protectMigrateCancel);
        protectMigrateRun.Content="Move to Pathweft";protectMigrateRun.SetResourceReference(StyleProperty,"DialogPrimary");
        AutomationProperties.SetName(protectMigrateRun,"Move GlassWire's rules to Pathweft");protectMigrateRun.Click+=(_,_)=>RunMigration();
        DockPanel.SetDock(protectMigrateRun,Dock.Right);footer.Children.Add(protectMigrateRun);
        stack.Children.Add(footer);
        protectMigrationResult.SetResourceReference(TextBlock.ForegroundProperty,"Muted");stack.Children.Add(protectMigrationResult);
        protectMigration.Child=stack;AutomationProperties.SetName(protectMigration,"GlassWire rules");
        cards.Children.Add(protectMigration);
    }

    void CloseMigration(){protectMigration.Visibility=Visibility.Collapsed;protectMigrateButton.Tag=null;}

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
        var plan=protectPlan=FirewallMigration.Plan(protectFirewall);
        bool moved=plan.GlassWire==0&&protectUndoStamp>0;
        protectMigrationText.Text=moved
            ?"GlassWire's rules were moved to Pathweft. Pathweft keeps the backup of the whole firewall policy and of every rule it removed; Undo the move puts GlassWire's rules back."
            :plan.GlassWire==0?"There are no GlassWire rules in Windows Firewall."
            :"Pathweft replaces GlassWire's rules with its own where removing them would change what is allowed or blocked, and removes the rest. It keeps a backup of the whole firewall policy and of every rule it removes; Undo the move puts GlassWire's rules back.";
        bool running=GlassWireRunning();
        protectMigrationWarning.Text=running?"GlassWire is running: its service would add its rules again. Close GlassWire and stop its service first, then move, then uninstall GlassWire.":"";
        protectMigrationWarning.Visibility=running&&plan.GlassWire>0?Visibility.Visible:Visibility.Collapsed;
        ShowFigures(plan);
        var rows=plan.Creates.OrderBy(c=>c.Action).ThenBy(c=>System.IO.Path.GetFileName(c.Path),StringComparer.OrdinalIgnoreCase)
            .Select(c=>new MigrationRow(c.Action=="block"?$"Kept as Pathweft blocks ({plan.KeptBlocks:N0})":$"Kept as Pathweft allows ({plan.KeptAllows:N0})",
                System.IO.Path.GetFileName(c.Path),c.Path,c.Dir=="in"?"Incoming":"Outgoing",FirewallState.ProfileText(c.Profiles),Capital(c.Reason)))
            .Concat(plan.Left.Select(r=>new MigrationRow($"Left in place ({plan.Left.Length:N0})",r.Name,r.Program,r.Dir=="in"?"Incoming":"Outgoing",FirewallState.ProfileText(r.Profiles),
                (r.Block?"Block":"Allow")+(r.Locked?", set by Group Policy":", limited to ports, addresses, services or interfaces"))))
            .ToList();
        var grouped=new ListCollectionView(rows);grouped.GroupDescriptions.Add(new PropertyGroupDescription(nameof(MigrationRow.Section)));
        protectMigrationTable.ItemsSource=grouped;
        protectMigrationTable.Visibility=rows.Count>0?Visibility.Visible:Visibility.Collapsed;
        protectMigrationFigures.Visibility=plan.GlassWire>0?Visibility.Visible:Visibility.Collapsed;
        protectMigrateRun.Visibility=plan.Removes.Length>0?Visibility.Visible:Visibility.Collapsed;
        protectMigrateRun.IsEnabled=plan.Removes.Length>0;
        protectMigrateCancel.Content=plan.Removes.Length>0?"Cancel":"Close";
        protectMigration.Visibility=Visibility.Visible;protectMigrateButton.Tag="on";
        protectRepairLoad=LoadRepairAsync();
    }

    static string Capital(string text)=>text.Length==0?text:char.ToUpperInvariant(text[0])+text[1..];

    void ShowFigures(MigrationPlan plan)
    {
        protectMigrationFigures.Children.Clear();protectMigrationFigures.RowDefinitions.Clear();
        (string Label,int Value)[] figures=[("GlassWire rules",plan.GlassWire),("Removed from Windows Firewall",plan.Removes.Length),("Kept as Pathweft block rules",plan.KeptBlocks),("Kept as Pathweft allow rules",plan.KeptAllows),
            ("Dropped, program no longer on disk",plan.Missing),("Dropped, rule disabled",plan.Disabled),("Dropped, already decided by Windows or other rules",plan.Redundant),("Left in place",plan.Left.Length)];
        int half=(figures.Length+1)/2;
        for(int r=0;r<half;r++)protectMigrationFigures.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        for(int i=0;i<figures.Length;i++)
        {
            int row=i%half,col=i/half*2;
            var label=new TextBlock{Text=figures[i].Label,FontSize=12,Margin=new Thickness(0,2,16,2)};label.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            var value=new TextBlock{Text=figures[i].Value.ToString("N0"),FontSize=12,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,2,32,2)};value.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
            Grid.SetRow(label,row);Grid.SetColumn(label,col);Grid.SetRow(value,row);Grid.SetColumn(value,col+1);
            protectMigrationFigures.Children.Add(label);protectMigrationFigures.Children.Add(value);
        }
    }

    // NET-61: the last move's backup gives the GlassWire rules it removed; the plan of the state before it, with
    // today's presence test, against what the move and repairs created gives the rules it left out.
    async Task LoadRepairAsync()
    {
        protectLeftOut=[];protectRepair.Visibility=Visibility.Collapsed;
        long stamp=protectUndoStamp;
        if(stamp==0)return;
        try
        {
            if(await networkClient.RequestAsync("protect_migrate_backup",new{stamp},CancellationToken.None) is not {} backup)return;
            var removed=backup.GetProperty("rules").EnumerateArray().Select(r=>new FirewallRule(r.GetProperty("name").GetString(),"GlassWire",r.GetProperty("program").GetString(),r.GetProperty("dir").GetString(),
                r.GetProperty("action").GetString()=="block",r.GetProperty("enabled").GetBoolean(),r.GetProperty("profiles").GetInt32(),false)).ToArray();
            var created=backup.GetProperty("created").EnumerateArray().Select(c=>(c.GetProperty("path").GetString(),c.GetProperty("dir").GetString(),c.GetProperty("action").GetString(),c.GetProperty("profiles").GetInt32())).ToArray();
            var now=protectFirewall;
            var missing=await Task.Run(()=>FirewallMigration.LeftOut(now,stamp,removed,created));
            if(stamp!=protectUndoStamp)return;
            protectLeftOut=missing;
            if(missing.Length==0)return;
            string Rule(MigrationCreate c)=>$"{System.IO.Path.GetFileName(c.Path)} {(c.Dir=="in"?"incoming":"outgoing")} {c.Action} on {FirewallState.ProfileText(c.Profiles)}";
            protectRepairText.Text=(missing.Length==1?"1 rule is missing from the last move: ":$"{missing.Length:N0} rules are missing from the last move: ")
                +string.Join("; ",missing.Take(3).Select(Rule))+(missing.Length>3?$"; {missing.Length-3:N0} more":"")
                +". Pathweft 1.1.162 and earlier counted a program it could not read, or one on a drive that was not connected, as no longer on disk.";
            protectRepair.ToolTip=string.Join("\n",missing.Select(c=>Rule(c)+" - "+c.Path));
            protectRepairButton.Content=missing.Length==1?"Add it":"Add them";
            protectRepair.Visibility=Visibility.Visible;
        }
        catch(Exception error)when(error is InvalidOperationException or KeyNotFoundException or FormatException){}
    }

    void RepairMigration()
    {
        if(protectBusy||protectLeftOut.Length==0||protectUndoStamp==0)return;
        protectChange=RepairMigrationAsync();
    }

    async Task RepairMigrationAsync()
    {
        protectBusy=true;protectMigrateRun.IsEnabled=protectMigrateUndo.IsEnabled=protectRepairButton.IsEnabled=false;
        try
        {
            long stamp=protectUndoStamp;var missing=protectLeftOut;
            protectMigrationResult.Text="Adding the rules missing from the last move…";
            var creates=missing.Select(c=>new{path=c.Path,dir=c.Dir,action=c.Action,profiles=c.Profiles}).ToArray();
            if(await networkClient.RequestAsync("protect_migrate_repair",new{stamp,creates},CancellationToken.None)==null){protectMigrationResult.Text=networkClient.LastError??"The network monitor service is not running.";return;}
            var job=await WaitMigrationAsync(stamp);
            var result=job.TryGetProperty("result",out var rr)?rr:default;
            int added=result.ValueKind==JsonValueKind.Object&&result.TryGetProperty("created",out var cr)&&cr.ValueKind==JsonValueKind.Array?cr.GetArrayLength():0;
            protectMigrationResult.Text=job.GetProperty("state").GetString()=="done"
                ?$"Added {added:N0} rule{(added==1?"":"s")} missing from the last move. Undo the move removes {(added==1?"it":"them")} with the others."
                :"Adding the missing rules did not finish: "+(result.ValueKind==JsonValueKind.Object&&result.TryGetProperty("error",out var e)&&e.ValueKind==JsonValueKind.String?e.GetString():"see the service log");
        }
        catch(InvalidOperationException error){protectMigrationResult.Text=error.Message;}
        finally{protectBusy=false;protectMigrateRun.IsEnabled=protectPlan is {Removes.Length:>0};protectMigrateUndo.IsEnabled=protectRepairButton.IsEnabled=true;}
        string said=protectMigrationResult.Text;
        await ReloadProtectKeepingStatus();
        if(protectMigration.Visibility==Visibility.Visible)await (protectRepairLoad=LoadRepairAsync());
        protectMigrationResult.Text=said;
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
