using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace FileExplorer;

// MAINT-94: the parts the uninstall, uninstall results, package confirmation and leftovers windows share: a state
// pill in its tone, a muted badge and one row per item (name, chips, a muted detail line).
internal static class MaintenanceDialogParts
{
    // The tone of an uninstall outcome (MaintenanceApps.Outcome.State).
    internal static string Tone(string state)=>state switch{"Removed"=>"NetworkAllowed","Failed" or "Still installed"=>"TransferError","Not waited"=>"TransferWarn",_=>"Muted"};
    internal static Border Pill(string text,string tone){var chip=PerformanceDetailBar.Chip(text,tone);chip.Tag=$"{text}={tone}";return chip;}
    internal static FrameworkElement Row(string name,string detail,string automation,params Border[] chips)
    {
        var title=new TextBlock{Text=name,FontSize=13,FontWeight=FontWeights.SemiBold,Margin=new(0,0,10,4),VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
        title.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        var head=new WrapPanel{Children={title}};foreach(var chip in chips)head.Children.Add(chip);
        var row=new StackPanel{Margin=new(0,4,0,6),Children={head}};
        if(!string.IsNullOrEmpty(detail))
        {
            var text=new TextBlock{Text=detail,FontSize=11,TextWrapping=TextWrapping.Wrap};text.SetResourceReference(TextBlock.ForegroundProperty,"Muted");row.Children.Add(text);
        }
        AutomationProperties.SetName(row,automation);
        return row;
    }
    // A coloured callout: a 1px border in the tone around wrapped text.
    internal static Border Callout(string text,string tone)
    {
        var label=new TextBlock{Text=text,FontSize=12,TextWrapping=TextWrapping.Wrap};label.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        var callout=new Border{BorderThickness=new(1),CornerRadius=new(6),Padding=new(10,6,10,6),Margin=new(0,0,0,10),Child=label,Tag="callout="+tone};
        callout.SetResourceReference(Border.BorderBrushProperty,tone);callout.SetResourceReference(Border.BackgroundProperty,"Palette.14FFFFFF");
        AutomationProperties.SetName(callout,text);return callout;
    }
    // Each row's automation name with the "text=tone" tags of its chips, for the checks.
    internal static string[] Rows(Panel list)=>list.Children.OfType<StackPanel>().Select(r=>AutomationProperties.GetName(r)+" ["+string.Join(", ",
        r.Children.OfType<WrapPanel>().SelectMany(w=>w.Children.OfType<Border>()).Select(b=>b.Tag as string).Where(t=>t!=null))+"]").ToArray();
}

// Uninstall confirmation (MAINT-34/35): names every app, says there is no Restore, and offers a
// restore point first (on when a desktop program is included) and quiet uninstall where declared.
// MAINT-94: each app is a row with its source badge and a "Quiet available" chip.
internal sealed class UninstallConfirmWindow : Window
{
    readonly CheckBox restorePoint=new(){Content="Create a Windows restore point first (administrator permission)",Margin=new(0,12,0,0)};
    readonly CheckBox quiet=new(){Content="Uninstall quietly where the app supports it",Margin=new(0,6,0,0),IsChecked=true};
    readonly StackPanel list=new();
    internal bool RestorePoint=>restorePoint.IsChecked==true;
    internal bool Quiet=>quiet.IsChecked==true;
#if DEBUG
    internal static Func<IReadOnlyList<InstalledApp>,(bool Accept,bool Quiet,bool RestorePoint)> AnswerForVerification;
    internal static UninstallConfirmWindow BuildForVerification(Window owner,IReadOnlyList<InstalledApp> apps)=>new(owner,apps);
    internal string[] RowsForVerification=>MaintenanceDialogParts.Rows(list);
#endif
    internal static (bool Accept,bool Quiet,bool RestorePoint) Ask(Window owner,IReadOnlyList<InstalledApp> apps)
    {
#if DEBUG
        if(AnswerForVerification!=null)return AnswerForVerification(apps);
#endif
        var dialog=new UninstallConfirmWindow(owner,apps);
        return dialog.ShowDialog()==true?(true,dialog.Quiet,dialog.RestorePoint):(false,false,false);
    }
    UninstallConfirmWindow(Window owner,IReadOnlyList<InstalledApp> apps)
    {
        Owner=owner;Title="Uninstall — Pathweft";Width=520;MinWidth=360;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;
        var body=new StackPanel();var surface=new Border{Background=MainWindow.Tint(),Padding=new(20),Child=body};Content=surface;
        body.Children.Add(new TextBlock{Text=apps.Count==1?"Uninstall "+apps[0].Name+"?":$"Uninstall {apps.Count} apps?",FontSize=18,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
        var note=new TextBlock{Text="Each app's own uninstaller runs, one at a time, in this order. Pathweft cannot undo an uninstall; reinstall from the app's source if you need it again.",TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,10)};
        note.SetResourceReference(TextBlock.ForegroundProperty,"Muted");body.Children.Add(note);
        foreach(var app in apps)
        {
            var chips=new List<Border>{MaintenanceDialogParts.Pill(app.Source,"Muted")};
            bool quietAvailable=app.Source==MaintenanceApps.Desktop&&app.Quiet.Length>0;
            if(quietAvailable)chips.Add(MaintenanceDialogParts.Pill("Quiet available","Accent"));
            string detail=string.Join(" · ",new[]{app.Publisher,app.Version}.Where(x=>!string.IsNullOrWhiteSpace(x)));
            list.Children.Add(MaintenanceDialogParts.Row(app.Name,detail,app.Name+" · "+app.Source+(quietAvailable?" · quiet available":""),[..chips]));
        }
        var scroll=new ScrollViewer{Content=list,MaxHeight=260,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};AutomationProperties.SetName(scroll,"Apps to uninstall");body.Children.Add(scroll);
        restorePoint.IsChecked=apps.Any(a=>a.Source==MaintenanceApps.Desktop);body.Children.Add(restorePoint);
        quiet.Visibility=apps.Any(a=>a.Source==MaintenanceApps.Desktop&&a.Quiet.Length>0)?Visibility.Visible:Visibility.Collapsed;body.Children.Add(quiet);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,18,0,0)};
        var accept=new Button{Content=apps.Count==1?"Uninstall":"Uninstall all",MinHeight=34,MinWidth=110,Margin=new(0,0,8,0)};
        var cancel=new Button{Content="Cancel",MinHeight=34,MinWidth=92,IsCancel=true,IsDefault=true};
        accept.SetResourceReference(StyleProperty,"DialogPrimary");
        cancel.SetResourceReference(StyleProperty,"DialogSecondary");
        accept.Click+=(_,_)=>DialogResult=true;buttons.Children.Add(accept);buttons.Children.Add(cancel);body.Children.Add(buttons);
        AuxiliaryWindows.Prepare(this,surface);
        Loaded+=(_,_)=>cancel.Focus();
    }
}

// MAINT-94: the results of uninstalling several apps: a summary of pills (removed, failed, other) and one row per app
// with its outcome as a coloured pill and the uninstaller's message, instead of a message box of text lines.
internal sealed class UninstallResultsWindow : Window
{
    readonly WrapPanel summary=new(){Margin=new(0,8,0,10)};
    readonly StackPanel list=new();
#if DEBUG
    internal static Action<UninstallResultsWindow> ShownForVerification;
    internal static UninstallResultsWindow BuildForVerification(Window owner,IReadOnlyList<(InstalledApp App,MaintenanceApps.Outcome Outcome)> results)=>new(owner,results);
    internal string[] SummaryForVerification=>summary.Children.OfType<Border>().Select(b=>b.Tag as string).ToArray();
    internal string[] RowsForVerification=>MaintenanceDialogParts.Rows(list);
#endif
    internal static void Show(Window owner,IReadOnlyList<(InstalledApp App,MaintenanceApps.Outcome Outcome)> results)
    {
        var window=new UninstallResultsWindow(owner,results);
#if DEBUG
        if(ShownForVerification!=null){ShownForVerification(window);return;}
#endif
        window.ShowDialog();
    }
    UninstallResultsWindow(Window owner,IReadOnlyList<(InstalledApp App,MaintenanceApps.Outcome Outcome)> results)
    {
        Owner=owner;Title="Uninstall results — Pathweft";Width=560;MinWidth=380;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;
        var body=new StackPanel();var surface=new Border{Background=MainWindow.Tint(),Padding=new(20),Child=body};Content=surface;
        int removed=results.Count(r=>r.Outcome.State=="Removed"),failed=results.Count(r=>MaintenanceDialogParts.Tone(r.Outcome.State)=="TransferError"),other=results.Count-removed-failed;
        body.Children.Add(new TextBlock{Text=removed==results.Count?$"{results.Count} apps uninstalled":$"{removed} of {results.Count} apps uninstalled",FontSize=18,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
        summary.Children.Add(MaintenanceDialogParts.Pill($"{removed} removed","NetworkAllowed"));
        if(failed>0)summary.Children.Add(MaintenanceDialogParts.Pill($"{failed} failed","TransferError"));
        if(other>0)summary.Children.Add(MaintenanceDialogParts.Pill($"{other} not finished","Muted"));
        body.Children.Add(summary);
        foreach(var (app,outcome) in results)
        {
            string state=outcome.State;
            list.Children.Add(MaintenanceDialogParts.Row(app.Name,outcome.Message,app.Name+": "+state+(outcome.Message.Length>0?" — "+outcome.Message:""),
                MaintenanceDialogParts.Pill(state,MaintenanceDialogParts.Tone(state)),MaintenanceDialogParts.Pill(app.Source,"Muted")));
        }
        var scroll=new ScrollViewer{Content=list,MaxHeight=340,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};AutomationProperties.SetName(scroll,"Uninstall results");body.Children.Add(scroll);
        var close=new Button{Content="Close",MinHeight=34,MinWidth=92,IsCancel=true,IsDefault=true,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,18,0,0)};
        close.SetResourceReference(StyleProperty,"DialogSecondary");close.Click+=(_,_)=>Close();body.Children.Add(close);
        AuxiliaryWindows.Prepare(this,surface);
        Loaded+=(_,_)=>close.Focus();
    }
}

// Leftovers of a removed app (MAINT-36). Likely findings are preselected; registry items are exported to a
// .reg backup before removal and Restore imports it; files and folders go to the Recycle Bin.
// MAINT-94: the confidence is a pill (Likely in the accent, others muted); the outcome is pills, the backup folder and
// the skipped items in an expander.
internal sealed class LeftoversWindow : Window
{
    internal sealed class Item
    {
        internal Leftover Leftover{get;}
        internal MaintenanceLeftovers.RecycleEligibility Eligibility{get;}
        public bool Selected{get;set;}
        public string Confidence=>Leftover.Confidence;
        public string Kind=>Leftover.Kind+(Leftover.Administrator?" · admin":"");
        public string Location=>Leftover.Display;
        public string Reason=>Eligibility==MaintenanceLeftovers.RecycleEligibility.Recyclable
            ?Leftover.Reason
            :Leftover.Reason+" — "+MaintenanceLeftovers.PermanentDeleteReason(Eligibility);
        internal Item(Leftover leftover, MaintenanceLeftovers.RecycleEligibility eligibility)
        {
            Leftover=leftover;
            Eligibility=eligibility;
            // PC-03: never preselect items that would be deleted permanently.
            Selected=leftover.Confidence==MaintenanceLeftovers.Likely
                &&Eligibility==MaintenanceLeftovers.RecycleEligibility.Recyclable;
        }
    }
    readonly InstalledApp app;readonly Item[] items;readonly string backupFolder;
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,10,0,0)};
    readonly StackPanel outcome=new(){Margin=new(0,10,0,0),Visibility=Visibility.Collapsed};
    string statusShown="";
    readonly Button remove=new(){Content="Remove selected",MinHeight=34,MinWidth=130,Margin=new(0,0,8,0)},restore=new(){Content="Restore registry backup",MinHeight=34,Margin=new(0,0,8,0),Visibility=Visibility.Collapsed};
    readonly List<string> backups=[];
    readonly ListView list=new(){Height=300};
    internal string Result{get;private set;}
#if DEBUG
    internal static Func<LeftoversWindow,Task> DriveForVerification;
    internal static LeftoversWindow BuildForVerification(Window owner,InstalledApp app,Leftover[] found)=>new(owner,app,found);
    internal Item[] ItemsForVerification=>items;
    internal Task RemoveForVerification()=>RemoveSelected();
    internal Task RestoreForVerification()=>RestoreBackups();
    internal string StatusForVerification=>statusShown;
    internal ListView ListForVerification=>list;
    internal void OutcomeForVerification(int removed,int skipped,string[] details,bool backup){if(backup)backups.Add(Path.Combine(backupFolder,"user.reg"));ShowOutcome(removed,skipped,details);}
    // The outcome as shown: pill tags, the backup line and the expander header with its rows.
    internal string[] OutcomePartsForVerification=>outcome.Children.OfType<FrameworkElement>().SelectMany(e=>e switch
    {
        WrapPanel w=>w.Children.OfType<Border>().Select(b=>"pill:"+b.Tag),
        TextBlock t=>["line:"+t.Text],
        Expander x=>new[]{"expander:"+x.Header+(x.IsExpanded?" (open)":"")}.Concat(((StackPanel)((ScrollViewer)x.Content).Content).Children.OfType<TextBlock>().Select(t=>"row:"+t.Text)),
        _=>[],
    }).ToArray();
#endif
    internal LeftoversWindow(Window owner,InstalledApp app,Leftover[] found,IReadOnlyDictionary<string,MaintenanceLeftovers.RecycleEligibility> eligibilities=null)
    {
        this.app=app;
        items=found.Select(x=>new Item(x,
            eligibilities!=null&&eligibilities.TryGetValue(x.Identity,out var e)?e:MaintenanceLeftovers.RecycleEligibility.Recyclable)).ToArray();
        backupFolder=Path.Combine(MaintenanceLeftovers.BackupRoot,DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+string.Concat(app.Name.Where(char.IsLetterOrDigit).Take(40)));
        Owner=owner;Title="Leftovers — Pathweft";Width=860;MinWidth=420;SizeToContent=SizeToContent.Height;WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;
        var body=new StackPanel();var surface=new Border{Background=MainWindow.Tint(),Padding=new(20),Child=body};Content=surface;
        body.Children.Add(new TextBlock{Text="Leftovers of "+app.Name,FontSize=18,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
        var note=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,10),Text=items.Length==0?"Nothing it left behind was found.":
            "Likely items are selected. Files and folders go to the Recycle Bin; registry items are saved to a backup you can restore. Nothing inside Windows or another app is listed."};
        note.SetResourceReference(TextBlock.ForegroundProperty,"Muted");body.Children.Add(note);
        var view=new GridView();
        var check=new FrameworkElementFactory(typeof(CheckBox));check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,new Binding("Selected"){Mode=BindingMode.TwoWay});
        view.Columns.Add(new GridViewColumn{Header="",CellTemplate=new DataTemplate{VisualTree=check},Width=56});
        view.Columns.Add(new GridViewColumn{Header="Confidence",CellTemplate=ConfidencePill(),Width=95});
        foreach(var (header,property,width) in new[]{("Kind","Kind",110d),("Location","Location",290d),("Why","Reason",220d)})
            view.Columns.Add(new GridViewColumn{Header=header,DisplayMemberBinding=new Binding(property),Width=width});
        list.View=view;list.ItemsSource=items;ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);list.Background=System.Windows.Media.Brushes.Transparent;list.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");
        AutomationProperties.SetName(list,"Leftover findings");if(items.Length>0)body.Children.Add(list);
        status.SetResourceReference(TextBlock.ForegroundProperty,"Muted");body.Children.Add(status);body.Children.Add(outcome);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,16,0,0)};
        var close=new Button{Content="Close",MinHeight=34,MinWidth=92,IsCancel=true};
        remove.SetResourceReference(StyleProperty,"DialogPrimary");restore.SetResourceReference(StyleProperty,"DialogSecondary");close.SetResourceReference(StyleProperty,"DialogSecondary");remove.Visibility=items.Length>0?Visibility.Visible:Visibility.Collapsed;
        remove.Click+=async(_,_)=>await Guard(RemoveSelected);restore.Click+=async(_,_)=>await Guard(RestoreBackups);close.Click+=(_,_)=>Close();
        buttons.Children.Add(remove);buttons.Children.Add(restore);buttons.Children.Add(close);body.Children.Add(buttons);
        AuxiliaryWindows.Prepare(this,surface);
    }
    // The Confidence cell: the level as a pill, outlined in the accent for Likely and muted otherwise.
    static DataTemplate ConfidencePill()
    {
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("Confidence"));
        text.SetValue(TextBlock.FontSizeProperty,11d);text.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);text.SetResourceReference(TextBlock.ForegroundProperty,"Muted");text.Name="label";
        var pill=new FrameworkElementFactory(typeof(Border));pill.Name="pill";
        pill.SetValue(Border.CornerRadiusProperty,new CornerRadius(9));pill.SetValue(Border.PaddingProperty,new Thickness(8,1,8,2));pill.SetValue(Border.BorderThicknessProperty,new Thickness(1));
        pill.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Left);pill.SetValue(TagProperty,"confidence");pill.SetResourceReference(Border.BorderBrushProperty,"Muted");
        pill.AppendChild(text);
        var template=new DataTemplate{VisualTree=pill};
        var likely=new DataTrigger{Binding=new Binding("Confidence"),Value=MaintenanceLeftovers.Likely};
        likely.Setters.Add(new Setter(Border.BorderBrushProperty,new DynamicResourceExtension("Accent"),"pill"));
        likely.Setters.Add(new Setter(TextBlock.ForegroundProperty,new DynamicResourceExtension("Accent"),"label"));
        template.Triggers.Add(likely);
        return template;
    }
    async Task Guard(Func<Task> action)
    {
        remove.IsEnabled=restore.IsEnabled=false;
        try{await action();}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or JsonException or System.ComponentModel.Win32Exception)
        {SetStatus(error.Message);}
        finally{remove.IsEnabled=true;restore.IsEnabled=true;}
    }
    void SetStatus(string text){status.Text=statusShown=text;status.Visibility=Visibility.Visible;outcome.Visibility=Visibility.Collapsed;}
    async Task RemoveSelected()
    {
        var chosenItems=items.Where(x=>x.Selected).ToArray();if(chosenItems.Length==0){SetStatus("Select the items to remove.");return;}
        var normal=chosenItems.Where(x=>x.Eligibility==MaintenanceLeftovers.RecycleEligibility.Recyclable).Select(x=>x.Leftover).ToArray();
        var permanent=chosenItems.Where(x=>x.Eligibility!=MaintenanceLeftovers.RecycleEligibility.Recyclable).Select(x=>x.Leftover).ToArray();
        bool allowPermanent=false;
        if(permanent.Length>0)
        {
            string body=$"{permanent.Length:N0} selected item(s) cannot go to the Recycle Bin and would be deleted for good:\n"
                +string.Join("\n",permanent.Take(5).Select(p=>p.Display))
                +(permanent.Length>5?$"\n… and {permanent.Length-5:N0} more":"");
            allowPermanent=PromptDialog.Choose(this,"Delete permanently?",body,"Delete for good","Skip") == 0;
        }
        SetStatus("Removing…");int removed=0,skipped=0;var details=new List<string>();
        var userNormal=normal.Where(x=>!x.Administrator).Select(x=>x.Identity).ToArray();
        if(userNormal.Length>0)
        {
            var result=await Task.Run(()=>MaintenanceLeftovers.Remove(app,userNormal,false,backupFolder,CancellationToken.None,allowPermanent:false));
            removed+=result.Removed;skipped+=result.Skipped;if(result.Backup!=null)backups.Add(result.Backup);if(result.Details.Length>0)details.Add(result.Details);
        }
        var userPermanent=permanent.Where(x=>!x.Administrator).Select(x=>x.Identity).ToArray();
        if(userPermanent.Length>0)
        {
            if(allowPermanent)
            {
                var result=await Task.Run(()=>MaintenanceLeftovers.Remove(app,userPermanent,false,backupFolder,CancellationToken.None,allowPermanent:true));
                removed+=result.Removed;skipped+=result.Skipped;if(result.Backup!=null)backups.Add(result.Backup);if(result.Details.Length>0)details.Add(result.Details);
            }
            else
            {
                skipped+=userPermanent.Length;
                foreach(var p in permanent.Where(x=>!x.Administrator))details.Add(p.Display+": skipped (would be deleted for good)");
            }
        }
        async Task Machine(string[] machine,bool forGood)
        {
            if(machine.Length==0)return;
            await using var client=new MaintenanceClient();
            var reply=await client.Start(new("remove-leftovers",MaintenanceLeftovers.Serialize(app,machine,forGood),backupFolder,null),true);
            if(!reply.Ok){skipped+=machine.Length;details.Add(reply.Message);return;}
            var result=JsonSerializer.Deserialize<LeftoverOutcome>(reply.Message)??throw new InvalidDataException("Invalid leftovers result");
            removed+=result.Removed;skipped+=result.Skipped;if(result.Backup!=null)backups.Add(result.Backup);if(result.Details.Length>0)details.Add(result.Details);
        }
        await Machine(normal.Where(x=>x.Administrator).Select(x=>x.Identity).ToArray(),false);
        var machinePermanent=permanent.Where(x=>x.Administrator).ToArray();
        if(allowPermanent)await Machine(machinePermanent.Select(x=>x.Identity).ToArray(),true);
        else
        {
            skipped+=machinePermanent.Length;
            foreach(var p in machinePermanent)details.Add(p.Display+": skipped (would be deleted for good)");
        }
        foreach(var item in items.Where(x=>x.Selected))item.Selected=false;list.Items.Refresh();
        ShowOutcome(removed,skipped,details.SelectMany(d=>d.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)).ToArray());
    }
    void ShowOutcome(int removed,int skipped,string[] details)
    {
        Result=$"{removed:N0} leftovers removed"+(skipped>0?$" · {skipped:N0} skipped":"");
        statusShown=Result+(backups.Count>0?" · registry backup saved in "+backupFolder:"")+(details.Length>0?"\n"+string.Join("\n",details):"");
        status.Visibility=Visibility.Collapsed;outcome.Children.Clear();
        var pills=new WrapPanel{Children={MaintenanceDialogParts.Pill($"{removed:N0} removed","NetworkAllowed")}};
        if(skipped>0)pills.Children.Add(MaintenanceDialogParts.Pill($"{skipped:N0} skipped","TransferWarn"));
        outcome.Children.Add(pills);
        if(backups.Count>0)
        {
            var line=new TextBlock{Text="Registry backup saved in "+backupFolder,FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(0,2,0,4)};line.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            outcome.Children.Add(line);
        }
        if(details.Length>0)
        {
            var rows=new StackPanel();
            foreach(string detail in details)rows.Children.Add(new TextBlock{Text=detail,FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(0,1,0,1)});
            var expander=new Expander{Header=$"Skipped items ({details.Length:N0})",IsExpanded=details.Length<=5,Margin=new(0,2,0,0),
                Content=new ScrollViewer{Content=rows,MaxHeight=160,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Margin=new(18,4,0,0)}};
            expander.SetResourceReference(ForegroundProperty,"Palette.E8EEF6");outcome.Children.Add(expander);
        }
        outcome.Visibility=Visibility.Visible;
        restore.Visibility=backups.Count>0?Visibility.Visible:Visibility.Collapsed;
    }
    async Task RestoreBackups()
    {
        foreach(string file in backups.ToArray())
        {
            if(Path.GetFileName(file).StartsWith("machine",StringComparison.OrdinalIgnoreCase))
            {
                await using var client=new MaintenanceClient();
                var reply=await client.Start(new("restore-leftovers","",file,null),true);if(!reply.Ok)throw new IOException(reply.Message);
            }
            else await MaintenanceLeftovers.Restore(file,CancellationToken.None);
            backups.Remove(file);
        }
        SetStatus("Registry backup restored. Removed files and folders are in the Recycle Bin.");restore.Visibility=Visibility.Collapsed;Result+=" · registry restored";
    }
    internal static async Task<string> Show(Window owner,InstalledApp app,Leftover[] found)
    {
        // PC-03: check Recycle Bin eligibility off the UI thread so large folders never block the window.
        var eligibilities=await Task.Run(()=>found.ToDictionary(
            x=>x.Identity,
            x=>x.Kind is "Folder" or "Shortcut"?MaintenanceLeftovers.CheckRecycleEligibility(x.Path):MaintenanceLeftovers.RecycleEligibility.Recyclable,
            StringComparer.OrdinalIgnoreCase));
        var window=new LeftoversWindow(owner,app,found,eligibilities);
#if DEBUG
        if(DriveForVerification!=null){await DriveForVerification(window);return window.Result;}
#endif
        window.ShowDialog();return window.Result;
    }
}
