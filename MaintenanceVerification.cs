#if DEBUG
using System.IO;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FileExplorer;

public partial class MainWindow
{
    internal async Task VerifyMaintenance32(string root,Action<bool,string> check)
    {
        string scoop=Environment.GetEnvironmentVariable("SCOOP"),cache=Environment.GetEnvironmentVariable("SCOOP_CACHE");
        try
        {
            ManagerCleanupVerification.Run(root,check);
            await ScoopCleanupVerification.Run(root,check);
            string uiScoop=Path.Combine(root,"ui-scoop");ScoopCleanupVerification.Package(uiScoop,"owned-ui-package");
            ScoopCleanupVerification.Package(uiScoop,"owned-ui-second");
            Environment.SetEnvironmentVariable("SCOOP",uiScoop);
            Environment.SetEnvironmentVariable("SCOOP_CACHE",Path.Combine(uiScoop,"cache"));
            await VerifyMaintenanceCore(root,check);
        }
        finally{Environment.SetEnvironmentVariable("SCOOP",scoop);Environment.SetEnvironmentVariable("SCOOP_CACHE",cache);}
    }
    async Task VerifyMaintenanceCore(string root,Action<bool,string> check)
    {
        performance.AutomaticIo=false;SetSinglePane(true);SetActive(Left);await S1Verification.Navigate(active,root);
        File.WriteAllText(Path.Combine(root,"selection.txt"),"Maintenance must preserve this browser");await S1Verification.Navigate(active,root);
        active.ListForVerification.SelectedItem=active.Items.First(x=>!x.IsUp);string path=active.Dir;var selection=active.Selected.Select(x=>x.Path).ToArray();
        MaintenanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;UpdateLayout();
        check(!maintenance.IsVisible&&PaneArea.IsVisible&&!AnalysisVisible&&Equals(MaintenanceCommand.Tag,"on")&&maintenance.Cards.IsVisible,"Brush first opens only the six Maintenance cards, keeping the file browser shown");
        check(MaintenanceCommand.IsEnabled&&PerformanceCommand.IsEnabled&&NetworkCommand.IsEnabled&&TerminalCommand.IsEnabled&&TransfersButton.IsEnabled&&HiddenToggle.IsEnabled&&AdministratorCommand.IsEnabled,"TOOLBAR-03 Maintenance cards with the files shown leave every command enabled");
        string automaticState=maintenance.State;
        await maintenance.CategoryForVerification("Cleanup");UpdateLayout();
        check(maintenance.IsVisible&&!PaneArea.IsVisible&&AnalysisVisible&&!TerminalCommand.IsEnabled&&MaintenanceCommand.IsEnabled&&!PerformanceCommand.IsEnabled&&!NetworkCommand.IsEnabled&&!AdministratorCommand.IsEnabled&&!HiddenToggle.IsEnabled,
            "TOOLBAR-03 Cleanup card opens the analysis section and disables every command except Maintenance itself, including Performance and the shield");
        check(!maintenance.ActionLabelsForVerification.Contains("Refresh")&&!maintenance.ActionLabelsForVerification.Contains("Analyze"),"Maintenance has no manual Refresh or generic Analyze action");
        var managerProgress=new CleanupProgressWindow(this,"Npm fixture",()=>{});
        managerProgress.Show();
        managerProgress.Report(new("Cleaning package cache","fixture-npm-cache",0,1347,0,0,0));
        await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);
        check(managerProgress.IndeterminateForVerification&&managerProgress.CountsForVerification.Contains("Manager command running"),
            "Manager-driven cleanup shows active indeterminate progress without a false per-entry count");
        managerProgress.Finish("Package-manager cache changed",true,"",failed:true);
        check(managerProgress.PhaseForVerification=="Cleanup failed","A rejected cache recheck is visibly a failure, not a finished cleanup");
        managerProgress.Close();
        check(maintenance.Rows.Items.Count==CleanupReview.Targets.Length&&maintenance.Rows.Items.Cast<MaintenanceRow>().All(r=>r.Bytes.HasValue||r.Id=="scoop-versions"&&r.State.Contains("obsolete versions")||r.Id.StartsWith("manager-",StringComparison.Ordinal))&&automaticState=="All categories reviewed. Nothing has been removed.","Actual Maintenance button automatically queues every read-only Cleanup estimate without selecting a row or requesting elevation");
        var managerRows=maintenance.Rows.Items.Cast<MaintenanceRow>().Where(r=>r.Id.StartsWith("manager-",StringComparison.Ordinal)).ToArray();
        string[] supportedStores=["manager-chocolatey","manager-npm","manager-pip","manager-dotnet-tool"];
        check(managerRows.Length==supportedStores.Length&&supportedStores.All(id=>managerRows.Any(r=>r.Id==id))&&
            managerRows.All(r=>r.State is not ("No safe cleanup" or "HTTP cache present")),
            "Cleanup lists only installed managers with a qualified native cache action");
        check(maintenance.Rows.Items.Cast<MaintenanceRow>().All(r=>!r.Summary.Contains("unavailable entries",StringComparison.OrdinalIgnoreCase)&&
            !r.Summary.Contains(":\\",StringComparison.Ordinal)&&!r.Summary.Contains("sizes unavailable",StringComparison.OrdinalIgnoreCase))&&
            managerRows.Where(r=>r.Id is "manager-npm" or "manager-pip" or "manager-dotnet-tool").All(r=>r.Details.Contains(":\\",StringComparison.Ordinal)),
            "Cleanup table shows concise action details while selected assessments retain exact cache paths and diagnostics");
        var chocolatey=managerRows.Single(r=>r.Id=="manager-chocolatey");
        check(managerRows.Where(r=>r.Id is "manager-npm" or "manager-pip" or "manager-dotnet-tool")
                .All(r=>r.State!="Unavailable"&&r.Bytes.HasValue&&r.Summary.StartsWith("Cached",StringComparison.Ordinal))&&
            managerRows.Single(r=>r.Id=="manager-dotnet-tool") is{Bytes:>=0} dotnetCache&&
            dotnetCache.CanChange==!dotnetCache.State.StartsWith("0 ",StringComparison.Ordinal)&&
            chocolatey.State!="Unavailable"&&chocolatey.Details.Contains("download",StringComparison.OrdinalIgnoreCase),
            "Installed native manager commands produce useful read-only counts and sizes where measurable");
        check(maintenance.Rows.SelectedItem==null,"Automatic analysis does not select a cleanup action on the user's behalf");
        maintenance.Rows.SelectedItem=maintenance.Rows.Items.Cast<MaintenanceRow>().Single(r=>r.Id=="windows-temp");
        check(!maintenance.CleanEnabledForVerification&&maintenance.ActionLabelsForVerification.Contains("Use administrator access")&&
            !AdministratorSession.Available,
            "Protected Cleanup requires its own explicit administrator review and no elevation starts on entry");
        maintenance.Rows.SelectedItem=null;
        var scoopRow=maintenance.Rows.Items.Cast<MaintenanceRow>().Single(r=>r.Id=="scoop-versions");maintenance.Rows.SelectedItem=scoopRow;
        check(scoopRow.State=="2 obsolete versions"&&maintenance.ExplanationForVerification.Contains("owned-ui-package"),"Automatic Scoop inventory and full candidate path reach the assessment independently of index coverage");
        int startupReads=MaintenanceStartup.ReadCountForVerification;
        maintenance.SelectCategoryForVerification("Startup");
        check(maintenance.Rows.Items.Count>0&&MaintenanceStartup.ReadCountForVerification==startupReads,
            "Cleanup-to-Startup displays cached Windows rows without a second startup enumeration");
        await maintenance.CategoryForVerification("Cleanup");
        using(var released=new ManualResetEventSlim())
        {
            var cleaningReached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ScoopCleanup.VersionDeleteStartedForVerification=_=>{cleaningReached.TrySetResult();released.Wait();};
            var cleaning=maintenance.ClickForVerification("Clean reviewed");
            CleanupProgressWindow progress=null;
            try
            {
                await cleaningReached.Task;await Dispatcher.InvokeAsync(()=>UpdateLayout(),System.Windows.Threading.DispatcherPriority.Background);
                progress=Application.Current.Windows.OfType<CleanupProgressWindow>().Single();
                check(progress.IsVisible&&maintenance.Rows.IsEnabled&&!maintenance.CleanEnabledForVerification,"Clean immediately shows its modeless progress window and leaves inspection usable while preventing duplicate actions");
                maintenance.SelectCategoryForVerification("Services");
                check(maintenance.Category=="Services"&&maintenance.Rows.IsEnabled&&maintenance.Rows.Items.Count>10&&!cleaning.IsCompleted,"Loaded categories remain navigable during the original native Clean operation");
                foreach(string theme in new[]{"dark","light"})foreach(double scale in new[]{1d,1.5})
                {
                    Settings.NativeMode=theme;Settings.TextScale=scale;ApplyAppearance();progress.UpdateLayout();
                    await S1Verification.Snapshot(progress,root,$"cleanup-progress-{theme}-{scale:0.0}");
                }
                progress.CancelButtonForVerification.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                check(progress.IsVisible&&!cleaning.IsCompleted,"Cancelling cleanup keeps progress visible until the native operation drains");
            }
            finally{released.Set();await cleaning;ScoopCleanup.VersionDeleteStartedForVerification=null;}
            check(progress?.IsVisible==true&&progress.PhaseForVerification=="Cleanup cancelled"&&progress.CancelButtonForVerification.Content is "Close","Cancelled cleanup reports its outcome and offers Close after the original operation drains");
            progress?.Close();
        }
        Settings.TextScale=1;Settings.NativeMode="dark";ApplyAppearance();
        await maintenance.CategoryForVerification("Cleanup");maintenance.Rows.SelectedItem=maintenance.Rows.Items.Cast<MaintenanceRow>().Single(r=>r.Id=="scoop-versions");
        await maintenance.ClickForVerification("Clean reviewed");
        string uiScoop=Environment.GetEnvironmentVariable("SCOOP");
        check(!Directory.Exists(Path.Combine(uiScoop,"apps","owned-ui-package","1.0"))&&Directory.Exists(Path.Combine(uiScoop,"apps","owned-ui-package","2.0")),"Actual Cleanup action removes the reviewed owned obsolete package and preserves its current version");
        VerifyMaintenanceSorting(maintenance,check);
        var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        maintenance.AnalyzeStepForVerification=async index=>{if(index==1){reached.TrySetResult();await resume.Task;}};
        var originalWork=maintenance.Show();await reached.Task;
        // Owner on 1.1.165: the Cleanup card was slow and the Windows apps card could not be clicked while Cleanup was sized.
        await maintenance.OverviewReadsForVerification;
        check(!originalWork.IsCompleted&&maintenance.CardEnabledForVerification("Windows apps")&&maintenance.CardEnabledForVerification("Security check"),
            "Windows apps and Security check are read while Cleanup is sized, and their cards can be clicked as soon as they are loaded");
        maintenance.SelectCategoryForVerification("Cleanup");
        check(maintenance.State.Contains("2 of "+CleanupReview.Targets.Length)&&maintenance.Rows.Items.Cast<MaintenanceRow>().Single(x=>x.Id=="user-temp").Bytes.HasValue,"Automatic Cleanup publishes completed category estimates before the queue finishes");
        check(maintenance.Rows.IsEnabled&&!maintenance.CleanEnabledForVerification,"Cleanup leaves inspection enabled while gating duplicate analysis and mutations");
        maintenance.Rows.SelectedItem=maintenance.Rows.Items.Cast<MaintenanceRow>().First();
        check(!string.IsNullOrEmpty(maintenance.ExplanationForVerification),"Selecting an actual result during analysis exposes its full details");
        maintenance.SelectCategoryForVerification("Services");
        check(maintenance.Category=="Services"&&maintenance.Rows.Items.Count>10&&maintenance.Rows.IsEnabled,"Actual category button opens already loaded Services while the original Cleanup scan remains active");
        maintenance.SelectCategoryForVerification("Cleanup");
        maintenance.CancelForVerification();resume.SetResult();await originalWork;maintenance.AnalyzeStepForVerification=null;
        check(maintenance.State.StartsWith("Cancelled")&&maintenance.Rows.Items.Cast<MaintenanceRow>().Single(x=>x.Id=="user-temp").Bytes.HasValue,"Actual Cancel drains the original analysis queue and retains completed reviews");
        maintenance.Rows.SelectedItem=null;await maintenance.CategoryForVerification("Cleanup");
        check(maintenance.State=="All categories reviewed. Nothing has been removed.","Returning to Cleanup automatically reruns the complete review after cancellation");
        reached=new(TaskCreationOptions.RunContinuationsAsynchronously);resume=new(TaskCreationOptions.RunContinuationsAsynchronously);
        maintenance.AnalyzeStepForVerification=async index=>{if(index==4){reached.TrySetResult();await resume.Task;}};
        originalWork=maintenance.Show();await reached.Task;maintenance.SelectCategoryForVerification("Cleanup");
        check(HiddenToggle.Visibility==Visibility.Visible&&Equals(HiddenToggle.Tag,"on")==Settings.ShowHidden,"Hidden-files eye stays visible and keeps showing its own setting in Maintenance");
        int diskTransitions=0;var diskEnabled=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(IsEnabledProperty,typeof(Button));
        EventHandler diskStateChanged=(_,_)=>diskTransitions++;diskEnabled.AddValueChanged(AnalyzeSpaceCommand,diskStateChanged);
        try{for(int i=0;i<12;i++){UpdateStats();UpdateCommandStates();}}
        finally{diskEnabled.RemoveValueChanged(AnalyzeSpaceCommand,diskStateChanged);}
        check(diskTransitions==0&&!AnalyzeSpaceCommand.IsEnabled,"Statistics and toolbar updates do not repeatedly re-enable/disable the disk-analysis command");
        bool backShown=BackToFilesShown();
        HistoryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));var leaving=maintenance.Ready;UpdateLayout();
        check(backShown&&PaneArea.IsVisible&&!maintenance.IsVisible&&maintenance.Cards.IsVisible&&maintenanceVisible&&!originalWork.IsCompleted&&HistoryShown(),"Issue 112 the caption's Back to files restores the file browser, leaves the Maintenance cards and original scan running, and is History again");
        var retiring=CloseMaintenance();
        PerformanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
        check(PerformanceMode&&PaneArea.IsVisible&&!changingPaneMode&&!originalWork.IsCompleted,"Performance mode is immediately usable while cancelled Maintenance work drains");
        PerformanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(!PerformanceMode&&!changingPaneMode,"A second mode action is not blocked by the previous scan's drainage");
        resume.SetResult();await originalWork;await leaving;await retiring;await paneModeWork;maintenance.AnalyzeStepForVerification=null;
        MaintenanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;UpdateLayout();
        check(!maintenance.IsVisible&&PaneArea.IsVisible&&maintenance.State=="All categories reviewed. Nothing has been removed.","Maintenance reopens cards-first after the original analysis and review disposal finish");
        check(maintenance.Cards.IsVisible&&!StatsRow.IsVisible&&!performance.IsVisible&&((System.Windows.Controls.Primitives.UniformGrid)maintenance.Cards).Children.Count==6,"Brush replaces the bottom statistics with exactly six maintenance summary tabs");
        check(!PerformanceMode&&PerformanceCommand.Tag==null&&System.Windows.Automation.AutomationProperties.GetItemStatus(PerformanceCommand)=="Off"&&
            PerformanceCommand.IsEnabled&&AdministratorCommand.IsEnabled&&TerminalCommand.IsEnabled&&HiddenToggle.IsEnabled&&MaintenanceCommand.IsEnabled&&
            System.Windows.Automation.AutomationProperties.GetItemStatus(AdministratorCommand)!="Explorer only"&&!AdministratorSession.Available,
            "TOOLBAR-03 Maintenance cards leave the file panes shown and every command enabled, without starting the Maintenance backend");
        MaintenanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;UpdateLayout();
        check(!maintenanceVisible&&StatsRow.IsVisible&&PerformanceCommand.IsEnabled&&NetworkCommand.IsEnabled&&MaintenanceCommand.IsEnabled&&TerminalCommand.IsEnabled&&HiddenToggle.IsEnabled&&AdministratorCommand.IsEnabled,"TOOLBAR-03 the brush again restores the statistics and every command");
        PerformanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;UpdateLayout();
        check(!maintenanceVisible&&!maintenance.IsVisible&&PerformanceMode&&MaintenanceCommand.Tag==null&&Equals(PerformanceCommand.Tag,"on")&&PaneArea.IsVisible&&
            PerformanceCommand.IsEnabled&&PerformanceCommand.Opacity==1&&AdministratorCommand.IsEnabled&&MaintenanceCommand.IsEnabled&&NetworkCommand.IsEnabled&&HiddenToggle.IsEnabled&&TerminalCommand.IsEnabled,
            "TOOLBAR-03 Performance cards keep the file panes shown and every command enabled, as Maintenance does");
        PerformanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;UpdateLayout();
        check(!PerformanceMode&&PerformanceCommand.Tag==null&&StatsRow.IsVisible&&PaneArea.IsVisible,"Performance toolbar switches off to the standard file view");
        PerformanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;performance.Select(PerformancePanel.Cpu);UpdateLayout();
        check(PerformanceMode&&performance.Analysis.IsVisible&&Equals(PerformanceCommand.Tag,"on"),"Performance owns the pane before switching to Maintenance");
        check(!AdministratorCommand.IsEnabled&&AdministratorCommand.Opacity==0.4&&System.Windows.Automation.AutomationProperties.GetItemStatus(AdministratorCommand)=="Explorer only"&&
            PerformanceCommand.IsEnabled&&!MaintenanceCommand.IsEnabled&&!NetworkCommand.IsEnabled&&!HiddenToggle.IsEnabled&&!PanesCommand.IsEnabled&&!TerminalCommand.IsEnabled,
            "A Performance panel replacing the files disables every command except Performance itself, including Maintenance and the shield");
        MaintenanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;UpdateLayout();
        check(!PerformanceMode&&!performance.IsVisible&&!performance.Analysis.IsVisible&&performance.Selected==-1&&PerformanceCommand.Tag==null,"Entering Maintenance exits the prior Performance cards and analysis");
        await CloseMaintenance();UpdateLayout();check(!PerformanceMode&&StatsRow.IsVisible&&PaneArea.IsVisible,"Leaving Maintenance returns to files rather than reviving hidden Performance");
        MaintenanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;
        VerifyMaintenanceGuidance(check);MaintenanceAppsVerification.Host(root,check);VerifySecurityCheck(check);
        foreach(string category in new[]{"Startup","Services","Windows tweaks","Windows apps","Security check"})
        {
            await maintenance.CategoryForVerification(category);check(!maintenance.State.Contains("failed",StringComparison.OrdinalIgnoreCase),"Native read-only category opens: "+category);
            check(category=="Windows apps"||maintenance.Rows.Items.Count>0,"Category exposes actual Windows rows: "+category);
            // Replacing the GridView creates new headers. Real clicks occur only
            // after they enter the visual tree; realize them before raising one.
            UpdateLayout();
            var headers=((GridView)maintenance.Rows.View).Columns.Select(x=>System.Windows.Automation.AutomationProperties.GetName((GridViewColumnHeader)x.Header)).ToArray();
            check(headers.Contains("Recommendation")== (category=="Windows tweaks"),"Recommendation column appears only for the reviewed Windows-tweak catalog: "+category);
            VerifyMaintenanceSorting(maintenance,check);
            if(category=="Startup")check(headers.Contains("Type")&&!headers.Contains("Size")&&maintenance.Rows.Items.Cast<MaintenanceRow>().Any(x=>x.Type=="Registry Run"),"Startup presents source Type and omits the irrelevant Size column");
            if(category=="Services")check(maintenance.Rows.Items.Count>10&&headers.Contains("Startup type")&&maintenance.Rows.Items.Cast<MaintenanceRow>().All(x=>x.State!="Not installed"),"Services enumerates installed SCM entries beyond the donor shortlist and exposes actual startup modes");
            var selected=((System.Windows.Controls.Primitives.UniformGrid)maintenance.Cards).Children.Cast<Button>().Where(x=>Equals(x.Tag,"on")).ToArray();
            check(selected.Length==1&&System.Windows.Automation.AutomationProperties.GetName(selected[0])==category+" maintenance","Bottom summary tab selects the actual main section: "+category);
        }
        await MaintenanceAppsVerification.Ui(maintenance,root,check);
        foreach(string theme in new[]{"dark","light"})foreach(double scale in new[]{1d,1.5})
        {
            Settings.NativeTheme=true;Settings.NativeMode=theme;Settings.TextScale=scale;ApplyAppearance();Width=1400;Height=850;UpdateLayout();
            await maintenance.CategoryForVerification("Windows tweaks");maintenance.Rows.SelectedIndex=0;UpdateLayout();
            var surfaces=TableSurface(maintenance.Rows).ToArray();check(surfaces.Length>0&&surfaces.All(b=>b.Color.A==0),"Maintenance table retains its transparent themed surface at "+theme+scale);
            await S1Verification.Snapshot(this,root,$"maintenance-{theme}-{scale:0.0}");
            await maintenance.CategoryForVerification("Windows apps");UpdateLayout();await S1Verification.Snapshot(this,root,$"maintenance-apps-{theme}-{scale:0.0}");
            check(maintenance.Rows.ActualHeight>120,"Windows apps table remains usable at "+theme+" / "+scale);
            await maintenance.CategoryForVerification("Windows tweaks");maintenance.Rows.SelectedIndex=0;UpdateLayout();
            check(maintenance.Rows.ActualHeight>120&&maintenance.Rows.ActualWidth>400,"Maintenance table remains usable at "+theme+" / "+scale);
        }
        await VerifyMaintenanceGuidanceUi(root,check);await VerifySecurityCheckUi(root,check);
        Width=820;UpdateLayout();await S1Verification.Snapshot(this,root,"maintenance-narrow");
        await maintenance.CategoryForVerification("Windows apps");UpdateLayout();await S1Verification.Snapshot(this,root,"maintenance-apps-narrow");
        check(maintenance.Rows.ActualHeight>100,"Narrow Windows apps keeps its table visible");
        await maintenance.CategoryForVerification("Windows tweaks");UpdateLayout();
        check(maintenance.Rows.ActualHeight>100&&maintenance.Rows.ActualWidth>=Math.Min(250,maintenance.ActualWidth-70),"Narrow main-pane maintenance keeps navigation and table visible within the available scaled width");
        Settings.TextScale=1;Settings.NativeMode="dark";ApplyAppearance();Width=1400;
        await maintenance.CategoryForVerification("Windows tweaks");
        var exported=maintenance.Rows.Items.Cast<MaintenanceRow>().First();string selectedFile=Path.Combine(root,"maintenance-selection.json");
        MaintenancePanel.WriteSelection(selectedFile,exported.Id);maintenance.ImportForVerification(selectedFile);
        check((maintenance.Rows.SelectedItem as MaintenanceRow)?.Id==exported.Id&&maintenance.State.Contains("Review and Apply"),"Export/import round-trip selects the supported tweak without applying it");
        File.WriteAllText(selectedFile,"{}");bool rejected=false;
        try{maintenance.ImportForVerification(selectedFile);}catch(InvalidDataException){rejected=true;}
        check(rejected,"Missing selection fields are rejected as a readable validation error rather than an unhandled UI task failure");

        // One newly created, task-owned Run value. No existing startup entry or
        // user-chosen setting is touched. Finally removes exactly this value.
        string name="Pathweft-verification-"+Guid.NewGuid().ToString("N"),id=Maintenance.StartupId("HKEY_CURRENT_USER",RegistryView.Registry64,name);
        using(var key=Registry.CurrentUser.CreateSubKey(Maintenance.RunPath))key.SetValue(name,"%TEMP%\\Pathweft-missing-fixture.exe",RegistryValueKind.ExpandString);
        try
        {
            startupReads=MaintenanceStartup.ReadCountForVerification;
            await maintenance.CategoryForVerification("Startup");
            check(MaintenanceStartup.ReadCountForVerification>startupReads,"Opening Startup rereads changed Windows startup sources without a Refresh button");
            maintenance.Rows.SelectedItem=maintenance.Rows.Items.Cast<MaintenanceRow>().Single(x=>x.Id==id);
            maintenance.Rows.ScrollIntoView(maintenance.Rows.SelectedItem);UpdateLayout();
            var container=(ListViewItem)maintenance.Rows.ItemContainerGenerator.ContainerFromItem(maintenance.Rows.SelectedItem);
            check(container!=null&&maintenance.ExplanationForVerification.Contains("Disable prevents")&&maintenance.ExplanationForVerification.Contains("%TEMP%"),"Selecting a startup entry exposes its effect and full raw command before acting");
            var assessment=FindMaintenanceAssessment(maintenance);
            assessment.Select(assessment.Text.IndexOf("%TEMP%",StringComparison.Ordinal),"%TEMP%\\Pathweft-missing-fixture.exe".Length);
            check(assessment.IsReadOnly&&assessment.SelectedText=="%TEMP%\\Pathweft-missing-fixture.exe"&&((System.Windows.Media.SolidColorBrush)assessment.Background).Color.A==0,"Actual themed assessment allows selecting the exact command for copying without editing or using the desktop clipboard");
            await maintenance.DoubleClickForVerification((GridViewColumnHeader)((GridView)maintenance.Rows.View).Columns[0].Header);
            await maintenance.DoubleClickForVerification(maintenance.Rows);
            using(var key=Registry.CurrentUser.OpenSubKey(Maintenance.RunPath))check(key.GetValueNames().Contains(name),"Double-clicking a header or blank table does not change the selected startup entry");
            var toggle=maintenance.DoubleClickForVerification(container);
            check(!maintenance.Rows.IsEnabled,"Actual double-click disables the table while the original native action runs");
            await toggle;
            using(var key=Registry.CurrentUser.OpenSubKey(Maintenance.RunPath))check(!key.GetValueNames().Contains(name)&&Maintenance.Undo().ContainsKey(id),"One startup row double-click disables the owned entry and journals its original value without a second confirmation");
            maintenance.Rows.ScrollIntoView(maintenance.Rows.SelectedItem);UpdateLayout();
            container=(ListViewItem)maintenance.Rows.ItemContainerGenerator.ContainerFromItem(maintenance.Rows.SelectedItem);
            await maintenance.DoubleClickForVerification(container);
            using(var key=Registry.CurrentUser.OpenSubKey(Maintenance.RunPath))check(key.GetValueKind(name)==RegistryValueKind.ExpandString&&!Maintenance.Undo().ContainsKey(id),"A second row double-click restores the saved startup value directly");
            await maintenance.ClickForVerification("Disable");
            using(var key=Registry.CurrentUser.OpenSubKey(Maintenance.RunPath))check(!key.GetValueNames().Contains(name)&&Maintenance.Undo().ContainsKey(id),"Explicit Disable executes directly with the same native worker and exact journal");
            maintenance.Rows.SelectedItem=maintenance.Rows.Items.Cast<MaintenanceRow>().Single(x=>x.Id==id);
            // A later external value must not be overwritten by Restore.
            using(var key=Registry.CurrentUser.OpenSubKey(Maintenance.RunPath,true))key.SetValue(name,"external-fixture",RegistryValueKind.String);
            await maintenance.ClickForVerification("Restore");
            using(var key=Registry.CurrentUser.OpenSubKey(Maintenance.RunPath))check((string)key.GetValue(name)=="external-fixture"&&maintenance.State.Contains("outside"),"Actual Restore refuses to overwrite a newer independently changed value");
            using(var key=Registry.CurrentUser.OpenSubKey(Maintenance.RunPath,true))key.DeleteValue(name);
            await maintenance.CategoryForVerification("Startup");maintenance.Rows.SelectedItem=maintenance.Rows.Items.Cast<MaintenanceRow>().Single(x=>x.Id==id);
            await maintenance.ClickForVerification("Restore");
            using(var key=Registry.CurrentUser.OpenSubKey(Maintenance.RunPath))check(key.GetValueKind(name)==RegistryValueKind.ExpandString&&(string)key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames)=="%TEMP%\\Pathweft-missing-fixture.exe"&&!Maintenance.Undo().ContainsKey(id),"Native restore preserves the raw expandable value, hive and view, and removes its completed journal record");
        }
        finally{using var key=Registry.CurrentUser.OpenSubKey(Maintenance.RunPath,true);key?.DeleteValue(name,false);}

        string temp=Path.GetTempPath(),candidate=Path.Combine(temp,"reviewed.txt"),changed=Path.Combine(temp,"changed.txt"),busy=Path.Combine(temp,"busy.txt"),added=Path.Combine(temp,"new.txt");
        File.WriteAllText(candidate,"remove only this unchanged task file");File.WriteAllText(changed,"original");File.WriteAllText(busy,"in use");
        string linked=Path.Combine(temp,"linked.txt"),linkedAlias=Path.Combine(root,"linked-alias.txt"),laterLinked=Path.Combine(temp,"later-linked.txt"),laterAlias=Path.Combine(root,"later-alias.txt");
        File.WriteAllText(linked,"preserve reviewed links");File.WriteAllText(laterLinked,"preserve links created after review");
        if(!MaintenanceFixtureLink(linkedAlias,linked,IntPtr.Zero))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        await maintenance.CategoryForVerification("Cleanup");maintenance.Rows.SelectedItem=maintenance.Rows.Items.Cast<MaintenanceRow>().Single(x=>x.Id=="user-temp");
        long? reviewed=maintenance.Rows.Items.Cast<MaintenanceRow>().Single(x=>x.Id=="user-temp").Bytes;
        UpdateLayout();
        var sizeHeader=(GridViewColumnHeader)((GridView)maintenance.Rows.View).Columns.Single(x=>((GridViewColumnHeader)x.Header).Tag as string=="Bytes").Header;
        sizeHeader.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await maintenance.CategoryForVerification("Cleanup");
        sizeHeader=(GridViewColumnHeader)((GridView)maintenance.Rows.View).Columns.Single(x=>((GridViewColumnHeader)x.Header).Tag as string=="Bytes").Header;
        check((maintenance.Rows.SelectedItem as MaintenanceRow)?.Id=="user-temp"&&System.Windows.Automation.AutomationProperties.GetItemStatus(sizeHeader)=="Ascending", "Automatic review replaces rows without losing selection or numeric sort");
        await maintenance.CategoryForVerification("Startup");await maintenance.CategoryForVerification("Cleanup");
        check(reviewed.HasValue&&maintenance.Rows.Items.Cast<MaintenanceRow>().Single(x=>x.Id=="user-temp").Bytes.HasValue&&maintenance.State=="All categories reviewed. Nothing has been removed."&&maintenance.CleanupSummaryForVerification!="—","Cleanup automatically completes a current review and summary after switching bottom tabs");
        check((maintenance.Rows.SelectedItem as MaintenanceRow)?.Id=="user-temp"&&System.Windows.Data.CollectionViewSource.GetDefaultView(maintenance.Rows.ItemsSource).SortDescriptions[0].PropertyName=="Bytes","Category navigation preserves the selected identity and category's sort");
        maintenance.Rows.SelectedItem=maintenance.Rows.Items.Cast<MaintenanceRow>().Single(x=>x.Id=="user-temp");
        await S1Verification.Snapshot(this,root,"maintenance-cleanup-reviewed");
        File.WriteAllText(changed,"changed since review");File.WriteAllText(added,"not reviewed");
        if(!MaintenanceFixtureLink(laterAlias,laterLinked,IntPtr.Zero))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        using(var held=new FileStream(busy,FileMode.Open,FileAccess.ReadWrite,FileShare.Read))
        {
            check(maintenance.ExplanationForVerification.Contains("New, changed and busy files are skipped"),"Selected Cleanup review explains its removal scope before the action");
            await maintenance.ClickForVerification("Clean reviewed");
            check(!File.Exists(candidate)&&File.Exists(changed)&&File.Exists(busy)&&File.Exists(added),"One explicit cleanup action deletes reviewed unchanged files and preserves new, changed and active files");
            check(File.Exists(linked)&&File.Exists(linkedAlias)&&File.Exists(laterLinked)&&File.Exists(laterAlias),"Cleanup skips hard links present during analysis and links created after its review");
            check(maintenance.State.Contains("removed")&&maintenance.State.Contains("skipped"),"Cleanup reports its actual removed and skipped counts");
        }
        await using(var client=new MaintenanceClient())
        {var bad=await client.Start(new("apply","not-a-maintenance-action",Maintenance.Journal,null),false);check(!bad.Ok,"Authenticated worker rejects unsupported actions without changing Windows");}
        await using(var client=new MaintenanceClient())
        {
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();bool stopped=false;
            try{await client.Start(new("analyze","user-temp",Maintenance.Journal,Path.Combine(root,"cancelled-review")),false,cancelled.Token);}catch(OperationCanceledException){stopped=true;}
            check(stopped,"Cancelling before admission does not leave a worker waiting for a disconnected owner");
        }
        await CloseMaintenance();UpdateLayout();
        check(PaneArea.IsVisible&&active.Dir==path&&active.Selected.Select(x=>x.Path).SequenceEqual(selection)&&TerminalCommand.IsEnabled,"Back/toggle restores the existing browser path, selection and file commands");
        string reviews=Path.Combine(DataFolder.Cache,"Maintenance");check(!Directory.Exists(reviews)||!Directory.EnumerateFiles(reviews).Any(),"Closing Maintenance retires transient cleanup review manifests");
        File.WriteAllText(Path.Combine(root,"maintenance-native.json"),JsonSerializer.Serialize(new{journal=Maintenance.Undo().Count,services=Maintenance.Services.Length,tweaks=Maintenance.Tweaks.Length,processOwned=true}));
    }
    static void VerifyMaintenanceSorting(MaintenancePanel panel,Action<bool,string> check)
    {
        var table=panel.Rows;var columns=((GridView)table.View).Columns;
        string selected=(table.SelectedItem as MaintenanceRow)?.Id;
        foreach(var column in columns)
        {
            var header=(GridViewColumnHeader)column.Header;string property=(string)header.Tag;
            if(string.IsNullOrEmpty(property))continue;
            string previous=System.Windows.Automation.AutomationProperties.GetItemStatus(header);
            header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(panel.Category=="Windows apps")continue;
            string direction=System.Windows.Automation.AutomationProperties.GetItemStatus(header);
            var view=System.Windows.Data.CollectionViewSource.GetDefaultView(table.ItemsSource);
            check(view.SortDescriptions[0].PropertyName==property&&direction.Length>0&&direction!=previous,"Actual sortable header selects "+panel.Category+" / "+property);
            var comparison=System.Collections.Comparer.Default;
            var grouped=table.Items.Cast<MaintenanceRow>().GroupBy(x=>panel.Category is "Windows tweaks" or "Windows apps" or "Security check"?x.Group:"");
            check(grouped.All(group=>{var values=group.Select(x=>typeof(MaintenanceRow).GetProperty(property).GetValue(x)).ToArray();return values.Zip(values.Skip(1),(a,b)=>direction=="Ascending"?comparison.Compare(a,b)<=0:comparison.Compare(a,b)>=0).All(x=>x);}),"Actual rows follow header ordering within setting categories: "+panel.Category+" / "+property);
            header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(System.Windows.Automation.AutomationProperties.GetItemStatus(header)!=direction,"Header reverses direction: "+property);
        }
        check((table.SelectedItem as MaintenanceRow)?.Id==selected,"Header sorting retains the selected identity");
        if(panel.Category=="Cleanup")
        {
            var original=table.ItemsSource;
            table.ItemsSource=new[]{new MaintenanceRow("kb","Kilobytes","This computer","Ready","",2048),new MaintenanceRow("mb","Megabytes","This computer","Ready","",1048576),new MaintenanceRow("b","Bytes","This computer","Ready","",10),new MaintenanceRow("unknown","Unknown","This computer","Pending","")};
            var header=(GridViewColumnHeader)columns.Single(c=>((GridViewColumnHeader)c.Header).Tag as string=="Bytes").Header;
            header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(table.Items.Cast<MaintenanceRow>().Where(x=>x.Bytes.HasValue).Select(x=>x.Bytes.Value).SequenceEqual(new long[]{10,2048,1048576}),"Size header compares bytes numerically across differently formatted units and unknown estimates");
            header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(table.Items.Cast<MaintenanceRow>().Where(x=>x.Bytes.HasValue).Select(x=>x.Bytes.Value).SequenceEqual(new long[]{1048576,2048,10}),"Numeric size order reverses correctly");
            table.ItemsSource=original;table.SelectedItem=table.Items.Cast<MaintenanceRow>().FirstOrDefault(x=>x.Id==selected);
        }
    }
    static IEnumerable<System.Windows.Media.SolidColorBrush> TableSurface(ListView table)
    {
        for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(table);i++)
            if(System.Windows.Media.VisualTreeHelper.GetChild(table,i) is Border border&&border.Background is System.Windows.Media.SolidColorBrush brush)yield return brush;
    }
    static TextBox FindMaintenanceAssessment(DependencyObject parent)
    {
        for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=System.Windows.Media.VisualTreeHelper.GetChild(parent,i);
            if(child is TextBox text&&System.Windows.Automation.AutomationProperties.GetName(text)=="Selected maintenance assessment")return text;
            if(FindMaintenanceAssessment(child) is { } found)return found;
        }
        return null;
    }
    // MAINT-80, run in the existing scenario: it only opens Maintenance, whose reads and Cleanup sizing change nothing.
    internal async Task VerifyMaintenanceCards(Action<bool,string> check)
    {
        EnsureMaintenance();
        var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        maintenance.AnalyzeStepForVerification=async index=>{if(index==1){reached.TrySetResult();await resume.Task;}};
        try
        {
            MaintenanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await reached.Task;await maintenance.OverviewReadsForVerification;
            check(maintenance.CardEnabledForVerification("Windows apps")&&maintenance.CardEnabledForVerification("Security check")&&!paneModeWork.IsCompleted,
                "Windows apps and Security check are read while Cleanup is sized, and their cards can be clicked as soon as they are loaded");
        }
        finally{resume.TrySetResult();}
        await paneModeWork;maintenance.AnalyzeStepForVerification=null;
        MaintenanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;
        check(!maintenanceVisible&&PaneArea.IsVisible,"Maintenance closes again after the card check");
    }
    [DllImport("kernel32.dll",EntryPoint="CreateHardLinkW",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool MaintenanceFixtureLink(string alias,string existing,IntPtr security);
}
#endif
