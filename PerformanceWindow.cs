using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer;

public partial class MainWindow
{
    PerformancePanel performance;
    MaintenancePanel maintenance;
    bool maintenanceVisible;
    bool maintenanceClosing,maintenanceClosed;
    bool changingPaneMode;
    Task paneModeWork=Task.CompletedTask;
    Task maintenanceRetiring=Task.CompletedTask;
    readonly Dictionary<PaneView,bool> performanceModes=new();
    // NET-26: the Network view is its own mode, not a Performance card.
    readonly Dictionary<PaneView,bool> networkModes=new();
    void InitializePerformance()
    {
        InitializeAdministrator();
        performance=new PerformancePanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,10,0,0)};
        Grid.SetRow(performance,1);((Grid)StatsRow.Parent).Children.Add(performance);
        Grid.SetRow(performance.Analysis,0);((Grid)StatsRow.Parent).Children.Add(performance.Analysis);
        performance.NetworkNotice+=ShowNetworkNotice;
        void Inset()=>performance.CaptionInset=CaptionButtons.ActualWidth+8;
        CaptionButtons.SizeChanged+=(_,_)=>Inset();Inset();
        // NET-30: Back to files in the Network view returns to the files and keeps the network widgets,
        // as the performance analysis keeps the performance cards.
        performance.AnalysisChanged+=()=>{ShowAnalysis();if(performance.Selected<0&&!maintenanceVisible)active?.FocusList();};
        IsVisibleChanged+=(_,_)=>RefreshPerformance();
        StateChanged+=(_,_)=>RefreshPerformance();
        Activated+=(_,_)=>performance.OwnerFocusChanged();Deactivated+=(_,_)=>performance.OwnerFocusChanged();
        Closed+=(_,_)=>{performance.DisposeAsync().AsTask().GetAwaiter().GetResult();};
        Closing+=async(_,e)=>
        {
            if(tray!=null&&!quitting){if(maintenanceVisible)await CloseMaintenance();return;}
            if(maintenance==null||maintenanceClosed)return;
            e.Cancel=true;if(maintenanceClosing)return;maintenanceClosing=true;
            await maintenance.DisposeAsync();maintenanceClosed=true;
            // A synchronously completed disposal is still inside WPF Closing.
            // Dispatch the second close after that cancelled event unwinds.
            _=Dispatcher.BeginInvoke(new Action(Close));
        };
    }
    // NET-11: a notable new program, in the status line and, with the notification area icon on, as a balloon.
    void ShowNetworkNotice(string text)
    {
        Status.Text=text;
        tray?.ShowBalloonTip(10000,"Pathweft network monitor",text,System.Windows.Forms.ToolTipIcon.Info);
    }
    async void Performance_Click(object sender,RoutedEventArgs e)
    {
        if(changingPaneMode)return;paneModeWork=TogglePerformance();await paneModeWork;
    }
    async Task TogglePerformance()
    {
        if(changingPaneMode)return;changingPaneMode=true;
        Task draining=Task.CompletedTask;
        try
        {
        if(maintenanceVisible)draining=CloseMaintenance();
        if(active==null)return;
        bool wasNetwork=NetworkMode;networkModes[active]=false;
        performanceModes[active]=!performanceModes.GetValueOrDefault(active);
        if(!performanceModes[active]||wasNetwork)performance.Select(-1);
        RefreshPerformance();ArrangeStats();
        }
        finally{changingPaneMode=false;}
        await draining;
    }
    // NET-14, NET-26, NET-30: like Performance, the Network button only swaps the bottom strip (to the
    // three network widgets) and leads back to the folder statistics; a widget opens the Network view.
    async void Network_Click(object sender,RoutedEventArgs e)
    {
        if(changingPaneMode)return;paneModeWork=ToggleNetwork();await paneModeWork;
    }
    bool NetworkMode=>!maintenanceVisible&&active!=null&&networkModes.GetValueOrDefault(active);
    async Task ToggleNetwork()
    {
        if(changingPaneMode)return;changingPaneMode=true;
        Task draining=Task.CompletedTask;
        try
        {
        if(maintenanceVisible)draining=CloseMaintenance();
        if(active==null)return;
        if(NetworkMode){networkModes[active]=false;performance.Select(-1);}
        else{performanceModes[active]=false;networkModes[active]=true;performance.Select(-1);}
        RefreshPerformance();ArrangeStats();
        }
        finally{changingPaneMode=false;}
        await draining;
    }
    bool PerformanceMode=>!maintenanceVisible&&active!=null&&performanceModes.GetValueOrDefault(active);
    void RefreshPerformance()
    {
        if(performance==null)return;
        performance.SetFolder(active?.Dir);performance.NetworkOnly=NetworkMode;
        Motion.SetShown(performance,!maintenanceVisible&&(PerformanceMode||NetworkMode)&&IsVisible&&WindowState!=WindowState.Minimized);
        ShowAnalysis();
        PerformanceCommand.Tag=PerformanceMode?"on":null;
        AutomationProperties.SetItemStatus(PerformanceCommand,PerformanceMode?"On":"Off");
        string label=PerformanceMode?"Show folder statistics":"Show performance";
        PerformanceCommand.ToolTip=label;AutomationProperties.SetName(PerformanceCommand,label);
    }
    bool AnalysisVisible=>maintenanceVisible&&maintenance?.Expanded==true||performance?.Selected>=0&&(PerformanceMode||NetworkMode);
    void ShowAnalysis()
    {
        if(performance==null)return;
        bool show=AnalysisVisible&&!maintenanceVisible;
        performance.Analysis.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        PaneArea.Visibility=AnalysisVisible?Visibility.Collapsed:Visibility.Visible;
        HiddenToggle.Visibility=Visibility.Visible;
        HiddenToggle.Tag=Settings.ShowHidden?"on":null;
        // One rule for the whole bar: it follows what is on screen. While the file panes show
        // (the Performance or Maintenance cards only replace the bottom statistics) every
        // command works as usual. A Performance panel or Maintenance category that replaces
        // the panes disables everything except its own button, which leads back; Transfers is
        // global. File actions thereby never target a selection hidden behind the view.
        bool files=!AnalysisVisible;
        var owner=files?null:maintenanceVisible?MaintenanceCommand:NetworkMode?NetworkCommand:PerformanceCommand;
        foreach(var button in CommandButtons.Children.OfType<Button>())
            if(button!=TransfersButton&&button!=AdministratorCommand&&button!=AnalyzeSpaceCommand&&button!=IndexContentsCommand)button.IsEnabled=files||button==owner||(button==NetworkCommand||button==PerformanceCommand)&&!maintenanceVisible;
        RefreshNetworkCommand();
        UpdateSpaceCommandState();
        MaintenanceCommand.Tag=maintenanceVisible?"on":null;
        UpdateAdministrator();
        AutomationProperties.SetItemStatus(MaintenanceCommand,maintenanceVisible?"On":"Off");
        MaintenanceCommand.ToolTip=maintenanceVisible?"Show folder statistics":"Show maintenance";
    }
    void RefreshNetworkCommand()
    {
        NetworkCommand.Tag=NetworkMode?"on":null;
        AutomationProperties.SetItemStatus(NetworkCommand,NetworkMode?"On":"Off");
        string network=NetworkMode?"Show files":"Show network";
        NetworkCommand.ToolTip=network;AutomationProperties.SetName(NetworkCommand,network);
    }
    async void Maintenance_Click(object sender,RoutedEventArgs e)
    {
        if(changingPaneMode)return;paneModeWork=ToggleMaintenance();await paneModeWork;
    }
    async Task ToggleMaintenance()
    {
        if(changingPaneMode)return;changingPaneMode=true;
        Task loading=Task.CompletedTask;
        try
        {
        if(maintenanceVisible){loading=CloseMaintenance();}
        else
        {
        if(maintenance==null)
        {
            maintenance=new();Grid.SetRow(maintenance,0);((Grid)StatsRow.Parent).Children.Add(maintenance);
            Grid.SetRow(maintenance.Cards,1);((Grid)StatsRow.Parent).Children.Add(maintenance.Cards);
            maintenance.AnalysisChanged+=ShowAnalysis;
            maintenance.Back+=()=>{ShowAnalysis();active?.FocusList();};
        }
        if(active!=null){performanceModes[active]=false;networkModes[active]=false;}
        performance.Select(-1);maintenanceVisible=true;ArrangeStats();loading=OpenMaintenance();
        }
        }
        finally{changingPaneMode=false;}
        await loading;
    }
    async Task OpenMaintenance()
    {
        await maintenanceRetiring;
        if(maintenanceVisible)await maintenance.Show();
    }
    async Task CloseMaintenance()
    {
        maintenanceVisible=false;maintenanceRetiring=maintenance?.Hide()??Task.CompletedTask;ArrangeStats();active?.FocusList();await maintenanceRetiring;
    }
}
