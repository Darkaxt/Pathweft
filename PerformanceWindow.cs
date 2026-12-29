using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer;

public partial class MainWindow
{
    PerformancePanel performance;
    MaintenancePanel maintenance;
    bool maintenanceVisible;
    bool maintenanceClosing,maintenanceClosed,performanceClosed;
    bool changingPaneMode;
    Task paneModeWork=Task.CompletedTask;
    Task maintenanceRetiring=Task.CompletedTask;
    readonly Dictionary<PaneView,bool> performanceModes=new();
    // NET-26: the Network view is its own mode, not a Performance card.
    readonly Dictionary<PaneView,bool> networkModes=new();
    // TOOLBAR-03: Performance, Network and Maintenance are one template of special mode, each with its
    // own cards and view. The mode's button swaps the bottom statistics for its cards and the files
    // stay; a card opens its view in the main pane and Back returns to the files with the cards kept;
    // the button again leads back to the folder statistics. While only the cards show, the
    // toolbar works as in plain browsing (another mode's button switches modes); while a mode's view
    // replaces the files, every other toolbar command is disabled (ShowAnalysis). Lights opens its
    // page at once, with its four tabs as cards under it, and the button or Back to files leads back.
    internal enum SpecialMode{None,Performance,Network,Maintenance,Lights}
    static readonly SpecialMode[] SpecialModes={SpecialMode.Performance,SpecialMode.Network,SpecialMode.Maintenance,SpecialMode.Lights};
    SpecialMode Mode=>maintenanceVisible?SpecialMode.Maintenance:lightsVisible?SpecialMode.Lights:active==null?SpecialMode.None
        :performanceModes.GetValueOrDefault(active)?SpecialMode.Performance:networkModes.GetValueOrDefault(active)?SpecialMode.Network:SpecialMode.None;
    Button ModeCommand(SpecialMode mode)=>mode switch{SpecialMode.Performance=>PerformanceCommand,SpecialMode.Network=>NetworkCommand,SpecialMode.Maintenance=>MaintenanceCommand,SpecialMode.Lights=>LightsCommand,_=>null};
    static string ModeLabel(SpecialMode mode)=>mode switch{SpecialMode.Performance=>"Show performance",SpecialMode.Network=>"Show network",_=>"Show maintenance"};
    void InitializePerformance()
    {
        InitializeAdministrator();
        performance=new PerformancePanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,10,0,0)};
        Grid.SetRow(performance,1);((Grid)StatsRow.Parent).Children.Add(performance);
        Grid.SetRow(performance.Analysis,0);((Grid)StatsRow.Parent).Children.Add(performance.Analysis);
        performance.NetworkNotice+=ShowNetworkNotice;
        performance.NetworkViewRequested+=async()=>{ShowFromTray();if(!NetworkMode)await ModeClick(SpecialMode.Network);if(NetworkMode)performance.ShowTrafficMonitor();};
        void Inset()=>performance.CaptionInset=CaptionButtons.ActualWidth+8;
        CaptionButtons.SizeChanged+=(_,_)=>Inset();Inset();
        // NET-30: Back to files in the Network view returns to the files and keeps the network widgets,
        // as the performance analysis keeps the performance cards.
        performance.AnalysisChanged+=()=>{ShowAnalysis();if(performance.Selected<0&&!maintenanceVisible)active?.FocusList();};
        IsVisibleChanged+=(_,_)=>RefreshPerformance();
        StateChanged+=(_,_)=>RefreshPerformance();
        Activated+=(_,_)=>performance.OwnerFocusChanged();Deactivated+=(_,_)=>performance.OwnerFocusChanged();
        Closing+=async(_,e)=>
        {
            if(tray!=null&&!quitting){if(maintenanceVisible)await CloseMaintenance();return;}
            bool disposeMaintenance=maintenance!=null&&!maintenanceClosed;
            bool disposePerformance=performance!=null&&!performanceClosed;
            if(!disposeMaintenance&&!disposePerformance)return;
            e.Cancel=true;if(maintenanceClosing)return;maintenanceClosing=true;
            if(disposeMaintenance){await maintenance.DisposeAsync();maintenanceClosed=true;}
            if(disposePerformance){await performance.DisposeAsync();performanceClosed=true;}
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
    async void Performance_Click(object sender,RoutedEventArgs e)=>await ModeClick(SpecialMode.Performance);
    // NET-14, NET-30: the Network button is a special mode like Performance (TOOLBAR-03).
    async void Network_Click(object sender,RoutedEventArgs e)=>await ModeClick(SpecialMode.Network);
    async void Maintenance_Click(object sender,RoutedEventArgs e)=>await ModeClick(SpecialMode.Maintenance);
    async Task ModeClick(SpecialMode mode)
    {
        if(changingPaneMode)return;paneModeWork=ToggleMode(mode);await paneModeWork;
    }
    Task TogglePerformance()=>ToggleMode(SpecialMode.Performance);
    Task ToggleNetwork()=>ToggleMode(SpecialMode.Network);
    Task ToggleMaintenance()=>ToggleMode(SpecialMode.Maintenance);
    // TOOLBAR-03: the one toggle of every special mode. Its button turns it on from the folder
    // statistics and off again; a mode that is on is left first (another mode's button stays enabled
    // while only the cards show; the toolbar disables it once a mode's view is open).
    async Task ToggleMode(SpecialMode mode)
    {
        if(changingPaneMode)return;changingPaneMode=true;
        Task work=Task.CompletedTask;
        try
        {
        var from=Mode;bool opening=mode==SpecialMode.Maintenance&&from!=mode;
        if(from==SpecialMode.Maintenance)work=CloseMaintenance();
        if(from==SpecialMode.Lights)CloseLights();
        if(active!=null){performanceModes[active]=false;networkModes[active]=false;}
        performance.Select(-1);
        if(opening){EnsureMaintenance();maintenanceVisible=true;}
        else if(mode==SpecialMode.Lights){if(from!=mode)OpenLights();}
        else if(mode!=from&&active!=null)(mode==SpecialMode.Performance?performanceModes:networkModes)[active]=true;
        RefreshPerformance();ArrangeStats();
        if(opening)work=OpenMaintenance();
        }
        finally{changingPaneMode=false;}
        await work;
    }
    bool PerformanceMode=>Mode==SpecialMode.Performance;
    internal bool NetworkMode=>Mode==SpecialMode.Network;
    void RefreshPerformance()
    {
        if(performance==null)return;
        performance.SetFolder(active?.Dir);performance.NetworkOnly=NetworkMode;
        Motion.SetShown(performance,!maintenanceVisible&&(PerformanceMode||NetworkMode)&&IsVisible&&WindowState!=WindowState.Minimized);
        ShowAnalysis();
    }
    bool AnalysisVisible=>lightsVisible||maintenanceVisible&&maintenance?.Expanded==true||performance?.Selected>=0&&(PerformanceMode||NetworkMode);
    void ShowAnalysis()
    {
        UpdateHistoryButton();
        if(performance==null)return;
        bool show=AnalysisVisible&&!maintenanceVisible&&!lightsVisible;
        if(lightsPage!=null)lightsPage.Visibility=lightsVisible?Visibility.Visible:Visibility.Collapsed;
        performance.Analysis.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        PaneArea.Visibility=AnalysisVisible?Visibility.Collapsed:Visibility.Visible;
        HiddenToggle.Visibility=Visibility.Visible;
        HiddenToggle.Tag=Settings.ShowHidden?"on":null;
        // TOOLBAR-03, one rule for the whole bar: while a special mode's view replaces the files, every
        // command except that mode's own button is disabled, including the other modes, Transfers, the
        // shield, Analyze space and Index contents; with only the mode's cards shown, nothing is disabled.
        var owner=AnalysisVisible?ModeCommand(Mode):null;
        foreach(var button in CommandButtons.Children.OfType<Button>())
            if(button!=AdministratorCommand&&button!=AnalyzeSpaceCommand&&button!=IndexContentsCommand)button.IsEnabled=owner==null||button==owner;
        foreach(var mode in SpecialModes)
        {
            var button=ModeCommand(mode);bool on=Mode==mode;
            button.Tag=on?"on":null;AutomationProperties.SetItemStatus(button,on?"On":"Off");
            if(mode==SpecialMode.Lights){ShowLightsTip();continue;}
            string label=on?"Show folder statistics":ModeLabel(mode);button.ToolTip=label;AutomationProperties.SetName(button,label);
        }
        UpdateSpaceCommandState();
        UpdateAdministrator();
    }
    // Issue 112: while a view replaces the files (an analysis, the Network view, Thermals, a Maintenance
    // category) the caption's History button is Back to files, in the same place in every view; with the
    // files shown (cards only included) it is History again.
    const string HistoryTip="Recent folders and closed tabs (Ctrl+Shift+T reopens the last closed tab)";
    void UpdateHistoryButton()
    {
        bool back=AnalysisVisible;
        HistoryButton.Content=back?"\uE72B":"\uE81C";
        HistoryButton.ToolTip=back?"Back to files":HistoryTip;
        AutomationProperties.SetName(HistoryButton,back?"Back to files":"History");
        // Audit issue 117: Back to files is reachable with Tab (the views' own buttons were); History stays out of the tab order.
        HistoryButton.Focusable=back;
    }
    // Back to files keeps the mode's cards: Maintenance collapses its category, the analyses deselect.
    void BackToFiles()
    {
        if(lightsVisible){_=ModeClick(SpecialMode.Lights);return;}
        if(maintenanceVisible&&maintenance?.Expanded==true)maintenance.GoBack();
        // Audit issue 116: Select(-1) puts the keyboard back on the card when it was in the panel; the files take it.
        else{performance?.Select(-1);active?.FocusList();}
    }
    void EnsureMaintenance()
    {
        if(maintenance!=null)return;
        maintenance=new();Grid.SetRow(maintenance,0);((Grid)StatsRow.Parent).Children.Add(maintenance);
        Grid.SetRow(maintenance.Cards,1);((Grid)StatsRow.Parent).Children.Add(maintenance.Cards);
        maintenance.AnalysisChanged+=ShowAnalysis;
        maintenance.Back+=()=>{ShowAnalysis();active?.FocusList();};
        maintenance.OpenInFiles+=path=>{if(System.IO.Directory.Exists(path))OpenLocation(path);else RevealItem(path);};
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
