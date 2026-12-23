using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FileExplorer;

// #48 WU-01..WU-09: Maintenance → Windows Update. The page shows at once and searches afterwards; changes go through
// the administrator session's maintenance worker. Available, Installed and Hidden come from one search, History from WUA's history.
// S166: the Policies tab (WU-07), the offline scan source (WU-08), and manual download with install from folder (WU-09).
internal sealed class WindowsUpdateView : Grid
{
    internal event Action Changed;
    internal static readonly string[] Tabs=["Available","Installed","Hidden","History","Policies"];
    sealed class Row
    {
        internal WuUpdate Update;internal Border Root;internal CheckBox Box;internal WrapPanel Pills;internal Grid Progress;internal ProgressBar Bar;internal TextBlock Phase;
        internal Border Result;internal TextBlock Reason;internal string ResultTone="";
    }
    sealed class PolicyParts{internal Border Now,Saved,Recommended;internal Button[] Choices;internal Button Apply,Restore;internal TextBlock Detail;internal ComboBox Day,Hour;}
    Border tabStrip;readonly Button[] tabButtons=new Button[Tabs.Length];readonly TextBlock[] tabCounts=new TextBlock[Tabs.Length];
    readonly Button windowsSource=new(){Content="Windows Update"},microsoftSource=new(){Content="Microsoft Update"},offlineSource=new(){Content="Offline scan"},lenovoSource=new(){Content="Lenovo"};
    readonly StackPanel options=new(){Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new(12,0,0,6)};
    readonly StackPanel banners=new();
    LenovoUpdatesView lenovoView;bool lenovoMode;
    readonly Button searchAgain=new(){Content="Search again",MinHeight=30,Margin=new(8,0,0,0)};
    readonly CheckBox superseded=new(){Content="Include superseded updates",VerticalAlignment=VerticalAlignment.Center,Margin=new(10,0,0,0)};
    readonly CheckBox manual=new(){Content="Manual download",VerticalAlignment=VerticalAlignment.Center,Margin=new(10,0,0,0)};
    readonly TextBlock intro=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,8)};
    // Searching: an indeterminate Accent bar with Stop.
    readonly Grid searching=new(){Margin=new(0,0,0,8),Visibility=Visibility.Collapsed};
    readonly ProgressBar searchBar=new(){IsIndeterminate=true,Height=4,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock searchText=new(){Margin=new(0,0,10,0),VerticalAlignment=VerticalAlignment.Center};
    readonly Button stopSearch=new(){Content="Stop",MinHeight=28,Margin=new(10,0,0,0)};
    readonly Border error=new(){CornerRadius=new(8),BorderThickness=new(1),Padding=new(12,8,12,8),Margin=new(0,0,0,8),Visibility=Visibility.Collapsed};
    readonly TextBlock errorTitle=new(){FontWeight=FontWeights.SemiBold},errorText=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,2,0,0)};
    readonly Border registration=new(){CornerRadius=new(8),BorderThickness=new(1),Padding=new(12,8,12,8),Margin=new(0,0,0,8),Visibility=Visibility.Collapsed};
    readonly TextBlock registrationText=new(){TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    readonly Button register=new(){Content="Register Microsoft Update",MinHeight=30,Margin=new(10,0,0,0)};
    readonly Border restart=new(){CornerRadius=new(8),BorderThickness=new(1),Padding=new(12,8,12,8),Margin=new(0,0,0,8),Visibility=Visibility.Collapsed};
    readonly TextBlock restartText=new(){TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.SemiBold};
    readonly Button restartNow=new(){Content="Restart now…",MinHeight=30,Margin=new(10,0,0,0)},restartLater=new(){Content="Later",MinHeight=30,Margin=new(8,0,0,0)};
    readonly StackPanel list=new();
    readonly ScrollViewer scroll=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    readonly TextBlock empty=new(){Margin=new(4,12,0,12),TextWrapping=TextWrapping.Wrap};
    // History: result filter and sortable headers above the rows.
    readonly StackPanel historyBar=new(){Orientation=Orientation.Horizontal,Margin=new(0,0,0,8),Visibility=Visibility.Collapsed};
    readonly string[] historyFilters=["All results","Succeeded","Succeeded with errors","Failed","Aborted"];
    readonly Button[] historyFilterButtons;
    string historyFilter="All results",historySort="Date";bool historyDescending=true;
    // The review card before installing or downloading.
    readonly Border review=new(){CornerRadius=new(8),BorderThickness=new(1),Padding=new(12,10,12,10),Margin=new(0,8,0,0),Visibility=Visibility.Collapsed};
    readonly TextBlock reviewTitle=new(){FontWeight=FontWeights.SemiBold,FontSize=14};
    readonly StackPanel reviewRows=new(){Margin=new(0,6,0,6)};
    // WU-15: the review card's totals are chips (size, licence terms, restart; for a folder, its results bar and legend).
    readonly WrapPanel reviewFacts=new(){VerticalAlignment=VerticalAlignment.Center};
    readonly Button reviewGo=new(){MinHeight=32,Margin=new(10,0,0,0)},reviewCancel=new(){Content="Cancel",MinHeight=32,Margin=new(8,0,0,0)};
    // The running operation: a determinate overall bar with "i / N" and Stop.
    readonly Grid operation=new(){Margin=new(0,8,0,0),Visibility=Visibility.Collapsed};
    readonly ProgressBar overall=new(){Maximum=100,Height=6,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock overallStep=new(){Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center,FontSize=11};
    // WU-15: the phase as a chip before the bar, the percent right-aligned after it.
    readonly Decorator phaseHost=new(){Margin=new(0,0,10,0),VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock overallPercent=new(){Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center,FontSize=11,MinWidth=34,TextAlignment=TextAlignment.Right};
    // WU-14: the update policies in effect, as chips; a click opens the Policies tab.
    readonly Button modePill=new(){MinHeight=28,Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};readonly WrapPanel modeChips=new();
    internal event Action<string> OpenFolder;
    // MAINT-96: Windows Update's downloaded files, measured after each search; the button opens their Cleanup row.
    internal event Action FreeDownloads;
    readonly Button freeDownloads=new(){Content="Free update downloads…"};long? downloadsSize=0;
    readonly TextBlock overallText=new(){Margin=new(0,4,0,0),TextTrimming=TextTrimming.CharacterEllipsis};
    readonly Button stopOperation=new(){Content="Stop",MinHeight=28,Margin=new(10,0,0,0)};
    readonly WrapPanel actions=new(){Margin=new(0,10,0,0)};
    readonly Button install=new(){Content="Install selected…"},download=new(){Content="Download only…"},hide=new(){Content="Hide"},unhide=new(){Content="Unhide"},
        uninstall=new(){Content="Uninstall…"},selectAll=new(){Content="Select all"},clear=new(){Content="Clear selection"},unregister=new(){Content="Unregister Microsoft Update"},
        downloadFiles=new(){Content="Download files…"},installFolder=new(){Content="Install from folder…"};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,0)};
    readonly MaintenanceStatusBar statusBar;
    readonly Dictionary<string,Row> rows=new();readonly HashSet<string> chosen=new();readonly Dictionary<string,WuItemResult> results=new();
    WuSearchResult found;WuHistoryEntry[] history=[];bool registered;string tab="Available",historyError;
    CancellationTokenSource searchStop,operationStop;Task searchTask,operationTask=Task.CompletedTask;bool searched,searchingNow,operating,disposed;string pendingReview;
    // WU-07: the state chosen on each policy card before Apply; WU-09: the folder the review card installs from.
    readonly Dictionary<string,string> policyChoice=new();readonly Dictionary<string,PolicyParts> policyCards=new();
    bool policyBusy;Task policyTask=Task.CompletedTask;string pendingFolder;
    internal bool Busy=>searchingNow||operating||policyBusy||(lenovoView?.Busy??false);
    internal int AvailableCount=>found?.Available.Length??0;
    internal (string Group,int Count)[] GroupCounts=>found==null?[]:WindowsUpdate.Groups.Select(g=>(g,found.Available.Count(u=>u.Group==g))).Where(x=>x.Item2>0).ToArray();
    internal bool Searched=>searched;
    internal string SearchError{get;private set;}

    internal WindowsUpdateView()
    {
        RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=GridLength.Auto});
        // Row 0: the tabs, then the sources with Search again, then the two options; a narrow page wraps them rather than cutting the tabs off.
        var top=new WrapPanel();
        var sources=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new(12,0,0,6)};
        sources.Children.Add(Pill(windowsSource,microsoftSource,offlineSource,lenovoSource));sources.Children.Add(searchAgain);
        options.Children.Add(superseded);options.Children.Add(manual);options.Children.Add(modePill);
        modePill.Content=modeChips;modePill.SetResourceReference(StyleProperty,"AuxiliaryAction");AutomationProperties.SetName(modePill,"Update policies now in effect");
        modePill.ToolTip="The update policies now in effect. Click to change them on the Policies tab.";modePill.Click+=(_,_)=>ShowTab("Policies");
        AutomationProperties.SetName(windowsSource,"Search Windows Update");AutomationProperties.SetName(microsoftSource,"Search Microsoft Update");AutomationProperties.SetName(offlineSource,"Search with the offline scan file");
        AutomationProperties.SetName(lenovoSource,"Search Lenovo updates");
        windowsSource.ToolTip="Updates for Windows, its drivers and Microsoft Defender";
        microsoftSource.ToolTip="Windows Update and updates for other Microsoft products, such as Office";
        offlineSource.ToolTip="Search with Microsoft's offline scan file (about 700 MB, downloaded again only when Microsoft publishes a newer one) instead of the Windows Update servers. "+
            "It finds security updates without contacting Windows Update; install what it finds with Manual download.";
        lenovoSource.ToolTip="Drivers, software and firmware from Lenovo for this PC";
        lenovoSource.Visibility=LenovoMachine.Read().IsLenovo?Visibility.Visible:Visibility.Collapsed;
        windowsSource.Click+=(_,_)=>ChooseSource("wu");microsoftSource.Click+=(_,_)=>ChooseSource("mu");offlineSource.Click+=(_,_)=>ChooseSource("offline");lenovoSource.Click+=(_,_)=>ChooseSource("lenovo");
        searchAgain.SetResourceReference(StyleProperty,"AuxiliaryAction");searchAgain.Click+=(_,_)=>StartSearch();
        superseded.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");superseded.IsChecked=Settings.WindowsUpdateSuperseded;
        superseded.ToolTip="Also list updates a newer update may already replace. Off by default.";
        superseded.Click+=(_,_)=>{Settings.WindowsUpdateSuperseded=superseded.IsChecked==true;Settings.Save();StartSearch();};
        manual.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");manual.IsChecked=Settings.WindowsUpdateManual;AutomationProperties.SetName(manual,"Manual download");
        manual.ToolTip="Download the selected updates' files into a folder you choose, and install update files from a folder. Off by default.";
        manual.Click+=(_,_)=>{Settings.WindowsUpdateManual=manual.IsChecked==true;Settings.Save();UpdateActions();};
        var tabs=new Button[Tabs.Length];
        for(int i=0;i<Tabs.Length;i++)
        {
            string name=Tabs[i];var content=new StackPanel{Orientation=Orientation.Horizontal};content.Children.Add(new TextBlock{Text=name,VerticalAlignment=VerticalAlignment.Center});
            tabCounts[i]=new TextBlock{Margin=new(6,0,0,0),VerticalAlignment=VerticalAlignment.Center,Opacity=.8};content.Children.Add(tabCounts[i]);
            tabs[i]=tabButtons[i]=new Button{Content=content};AutomationProperties.SetName(tabButtons[i],name=="Policies"?"Update policies":name+" updates");tabButtons[i].Click+=(_,_)=>ShowTab(name);
        }
        tabStrip=Pill(tabs);tabStrip.Margin=new(0,0,0,6);top.Children.Add(tabStrip);top.Children.Add(sources);top.Children.Add(options);
        var head=new StackPanel();head.Children.Add(top);head.Children.Add(intro);intro.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        intro.Text="Windows Update as Windows sees it, without its Settings page: install, download only, hide or uninstall updates, read the history and set the update policies. "+
            "Searching and the history are read as you; every change runs in Pathweft's administrator session.";
        Children.Add(head);
        // Row 1: the searching strip, the error callout, Microsoft Update registration and the restart banner.
        SetRow(banners,1);Children.Add(banners);
        searching.ColumnDefinitions.Add(new(){Width=GridLength.Auto});searching.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});searching.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        searchText.SetResourceReference(TextBlock.ForegroundProperty,"Muted");SetColumn(searchBar,1);SetColumn(stopSearch,2);
        searching.Children.Add(searchText);searching.Children.Add(searchBar);searching.Children.Add(stopSearch);
        stopSearch.SetResourceReference(StyleProperty,"AuxiliaryAction");stopSearch.Click+=(_,_)=>searchStop?.Cancel();AutomationProperties.SetName(stopSearch,"Stop searching");
        banners.Children.Add(searching);
        var errorBody=new StackPanel();errorBody.Children.Add(errorTitle);errorBody.Children.Add(errorText);error.Child=errorBody;
        Callout(error,"TransferError");errorTitle.SetResourceReference(TextBlock.ForegroundProperty,"TransferError");errorText.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        banners.Children.Add(error);
        var regRow=new DockPanel();DockPanel.SetDock(register,Dock.Right);regRow.Children.Add(register);regRow.Children.Add(registrationText);registration.Child=regRow;
        Callout(registration,"Accent");registrationText.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        register.SetResourceReference(StyleProperty,"AuxiliaryAction");register.Click+=(_,_)=>_=Register(true);banners.Children.Add(registration);
        var restartRow=new DockPanel();var restartButtons=new StackPanel{Orientation=Orientation.Horizontal};restartButtons.Children.Add(restartNow);restartButtons.Children.Add(restartLater);
        DockPanel.SetDock(restartButtons,Dock.Right);restartRow.Children.Add(restartButtons);restartRow.Children.Add(restartText);restart.Child=restartRow;
        Callout(restart,"TransferWarn");restartText.SetResourceReference(TextBlock.ForegroundProperty,"TransferWarn");
        restartNow.SetResourceReference(StyleProperty,"AuxiliaryAction");restartLater.SetResourceReference(StyleProperty,"AuxiliaryAction");
        restartNow.Click+=(_,_)=>RestartNow();restartLater.Click+=(_,_)=>{restart.Visibility=Visibility.Collapsed;Changed?.Invoke();};
        banners.Children.Add(restart);
        // History filter pill.
        var filterLabel=new TextBlock{Text="Result",VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,8,0)};filterLabel.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        historyBar.Children.Add(filterLabel);
        historyFilterButtons=historyFilters.Select(f=>{var b=new Button{Content=f};b.Click+=(_,_)=>{historyFilter=f;RenderHistory();};return b;}).ToArray();
        historyBar.Children.Add(Pill(historyFilterButtons));banners.Children.Add(historyBar);
        // Row 2: the list.
        var listArea=new StackPanel();listArea.Children.Add(list);listArea.Children.Add(empty);empty.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        scroll.Content=listArea;SetRow(scroll,2);Children.Add(scroll);
        // Row 3: the review card.
        var reviewBody=new StackPanel();reviewBody.Children.Add(reviewTitle);reviewBody.Children.Add(reviewRows);
        var reviewFoot=new DockPanel();var reviewButtons=new StackPanel{Orientation=Orientation.Horizontal};reviewButtons.Children.Add(reviewGo);reviewButtons.Children.Add(reviewCancel);
        DockPanel.SetDock(reviewButtons,Dock.Right);reviewFoot.Children.Add(reviewButtons);reviewFoot.Children.Add(reviewFacts);reviewBody.Children.Add(reviewFoot);
        review.Child=reviewBody;review.SetResourceReference(Border.BackgroundProperty,"Palette.0AFFFFFF");review.SetResourceReference(Border.BorderBrushProperty,"CardBorder");
        reviewGo.SetResourceReference(StyleProperty,"DialogPrimary");reviewCancel.SetResourceReference(StyleProperty,"AuxiliaryAction");
        reviewGo.Click+=(_,_)=>
        {
            string op=pendingReview,folder=pendingFolder;HideReview();
            if(op=="install-folder"&&folder!=null)operationTask=InstallFolder(folder);else if(op!=null)operationTask=RunOperation(op,Chosen().Select(u=>u.Id).ToArray());
        };
        reviewCancel.Click+=(_,_)=>HideReview();
        SetRow(review,3);Children.Add(review);
        // Row 4: the running operation.
        operation.ColumnDefinitions.Add(new(){Width=GridLength.Auto});operation.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        operation.ColumnDefinitions.Add(new(){Width=GridLength.Auto});operation.ColumnDefinitions.Add(new(){Width=GridLength.Auto});operation.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        operation.RowDefinitions.Add(new(){Height=GridLength.Auto});operation.RowDefinitions.Add(new(){Height=GridLength.Auto});
        SetColumn(overall,1);SetColumn(overallPercent,2);SetColumn(overallStep,3);SetColumn(stopOperation,4);SetRow(overallText,1);SetColumnSpan(overallText,5);
        overallStep.SetResourceReference(TextBlock.ForegroundProperty,"Muted");overallText.SetResourceReference(TextBlock.ForegroundProperty,"Muted");overallPercent.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        System.Windows.Documents.Typography.SetNumeralAlignment(overallStep,FontNumeralAlignment.Tabular);System.Windows.Documents.Typography.SetNumeralAlignment(overallPercent,FontNumeralAlignment.Tabular);
        operation.Children.Add(phaseHost);operation.Children.Add(overall);operation.Children.Add(overallPercent);operation.Children.Add(overallStep);operation.Children.Add(stopOperation);operation.Children.Add(overallText);
        stopOperation.SetResourceReference(StyleProperty,"AuxiliaryAction");stopOperation.Click+=(_,_)=>StopOperation();AutomationProperties.SetName(stopOperation,"Stop the Windows Update operation");
        SetRow(operation,4);Children.Add(operation);
        // Row 5: actions; row 6: the status bar with its result pills.
        freeDownloads.ToolTip="Open Cleanup at Windows Update downloads: the files Windows Update keeps after installing. Review and clean them there.";
        freeDownloads.Click+=(_,_)=>FreeDownloads?.Invoke();
        foreach(var button in new[]{install,download,hide,downloadFiles,installFolder,unhide,uninstall,selectAll,clear,unregister,freeDownloads})
        {button.MinHeight=32;button.Margin=new(0,0,8,6);button.SetResourceReference(StyleProperty,"AuxiliaryAction");AutomationProperties.SetName(button,(string)button.Content);actions.Children.Add(button);}
        install.ToolTip="Review the selected updates, then download and install them in the administrator session";
        download.ToolTip="Download the selected updates without installing them";
        hide.ToolTip="Hide the selected updates: Windows stops offering them until you unhide them";
        uninstall.ToolTip="Remove the selected updates with Windows' own wusa. Only updates Windows marks as removable can be selected together.";
        install.Click+=(_,_)=>ShowReview("install");download.Click+=(_,_)=>ShowReview("download");
        hide.Click+=(_,_)=>operationTask=RunOperation("hide",Chosen().Select(u=>u.Id).ToArray());unhide.Click+=(_,_)=>operationTask=RunOperation("unhide",Chosen().Select(u=>u.Id).ToArray());
        uninstall.Click+=(_,_)=>Uninstall();unregister.Click+=(_,_)=>_=Register(false);
        downloadFiles.ToolTip="Download the selected updates' files into a folder you choose, one subfolder per KB, without installing them";
        installFolder.ToolTip="Install the update files (.msu, .cab, .msi, .exe) in a folder, after a review, in the administrator session";
        downloadFiles.Click+=(_,_)=>operationTask=DownloadFiles();installFolder.Click+=(_,_)=>ChooseInstallFolder();
        selectAll.Click+=(_,_)=>{foreach(var row in VisibleRows())row.Box.IsChecked=true;};clear.Click+=(_,_)=>{foreach(var row in rows.Values)row.Box.IsChecked=false;};
        SetRow(actions,5);Children.Add(actions);
        status.SetResourceReference(TextBlock.ForegroundProperty,"Muted");statusBar=new(status,(text,tone)=>{var pill=Chip(text,tone);pill.Tag=tone;return pill;});
        SetRow(statusBar.Root,6);Children.Add(statusBar.Root);
        status.Text="Not searched yet.";
        ShowTab("Available");UpdateSource();
    }

    static Border Pill(params Button[] segments)
    {
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(var segment in segments){segment.SetResourceReference(StyleProperty,"NetworkSegment");row.Children.Add(segment);}
        var pill=new Border{Child=row,VerticalAlignment=VerticalAlignment.Center};pill.SetResourceReference(StyleProperty,"NetworkPill");return pill;
    }
    static void Callout(Border border,string tone){border.SetResourceReference(Border.BorderBrushProperty,tone);border.SetResourceReference(Border.BackgroundProperty,"Palette.0AFFFFFF");}
    void SetPhase(string phase,double? percent=null)
    {
        phaseHost.Child=Chip(phase,phase switch{"Downloading" or "Removing"=>"Accent","Installing"=>"NetworkAllowed",_=>"Muted"});
        overallPercent.Text=percent is {} p?$"{p:0}%":"";
    }
    void RenderMode()
    {
        modeChips.Children.Clear();modePill.Visibility=tab=="Policies"?Visibility.Collapsed:Visibility.Visible;
        static string Read(string key)
        {
            try{return WindowsUpdatePolicies.Read(key,null).State;}
            catch(Exception failure)when(failure is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException){return "unreadable";}
        }
        var au=WindowsUpdatePolicies.Find("au");string state=Read("au");
        string label=au.Choices.FirstOrDefault(c=>c.Key==state)?.Label??(state=="custom"?"Custom value":"Cannot be read");
        modeChips.Children.Add(Chip("Updates: "+label,state==au.Recommended?"NetworkAllowed":state is "custom" or "unreadable"?"TransferWarn":"Muted"));
        if(Read("facilitators")=="disabled")modeChips.Children.Add(Chip("Facilitators disabled","TransferWarn"));
        if(Read("block")=="blocked")modeChips.Children.Add(Chip("Servers blocked","TransferError"));
    }
    // Outlined, as the Maintenance chips: a filled chip in the warning colour leaves too little contrast for its label.
    internal static Border Chip(string text,string tone)
    {
        var label=new TextBlock{Text=text,FontSize=11,FontWeight=FontWeights.SemiBold};
        var chip=new Border{Child=label,CornerRadius=new(9),Padding=new(8,1,8,2),Margin=new(0,0,6,2),BorderThickness=new(1),VerticalAlignment=VerticalAlignment.Center,Tag=tone};
        chip.SetResourceReference(Border.BorderBrushProperty,tone);label.SetResourceReference(TextBlock.ForegroundProperty,tone);return chip;
    }

    // Opening the category searches once; Search again repeats it.
    internal void EnsureSearched(){if(lenovoMode)lenovoView?.EnsureSearched();else if(!searched&&!Busy)StartSearch();}
    internal void StopSearch(){searchStop?.Cancel();lenovoView?.StopSearch();}

    void ChooseSource(string source)
    {
        if(source=="lenovo")
        {
            if(lenovoMode)return;
            lenovoMode=true;
            if(lenovoView==null)
            {
                lenovoView=new LenovoUpdatesView();lenovoView.Changed+=()=>Changed?.Invoke();
                SetRow(lenovoView,1);SetRowSpan(lenovoView,6);Children.Add(lenovoView);
            }
            SetWindowsUpdateVisible(false);lenovoView.Visibility=Visibility.Visible;
            UpdateSource();lenovoView.EnsureSearched();Changed?.Invoke();
            return;
        }
        bool leavingLenovo=lenovoMode;
        if(lenovoMode)
        {
            lenovoMode=false;
            if(lenovoView!=null)lenovoView.Visibility=Visibility.Collapsed;
            SetWindowsUpdateVisible(true);
        }
        if(!leavingLenovo&&Settings.WindowsUpdateSource==source)return;
        Settings.WindowsUpdateSource=source;Settings.Save();UpdateSource();StartSearch();
    }
    void SetWindowsUpdateVisible(bool visible)
    {
        var v=visible?Visibility.Visible:Visibility.Collapsed;
        tabStrip.Visibility=v;searchAgain.Visibility=v;options.Visibility=v;intro.Visibility=v;
        banners.Visibility=v;scroll.Visibility=v;actions.Visibility=v;statusBar.Root.Visibility=v;
        if(!visible){review.Visibility=Visibility.Collapsed;operation.Visibility=Visibility.Collapsed;}
    }
    void UpdateSource()
    {
        string source=Settings.WindowsUpdateSource;bool microsoft=source=="mu",offline=source=="offline";
        windowsSource.Tag=!lenovoMode&&!microsoft&&!offline?"on":null;
        microsoftSource.Tag=!lenovoMode&&microsoft?"on":null;
        offlineSource.Tag=!lenovoMode&&offline?"on":null;
        lenovoSource.Tag=lenovoMode?"on":null;
        registration.Visibility=!lenovoMode&&microsoft&&searched&&!registered?Visibility.Visible:Visibility.Collapsed;
        registrationText.Text="Microsoft Update is not registered on this PC, so it offers nothing beyond Windows Update. Registering it adds updates for other Microsoft products.";
        unregister.Visibility=!lenovoMode&&microsoft&&registered&&tab!="Policies"?Visibility.Visible:Visibility.Collapsed;
    }

    // After an operation the search refreshes the tabs but keeps the operation's summary in the status bar.
    void StartSearch(bool keepSummary=false)
    {
        if(disposed||operating)return;
        searchStop?.Cancel();var stop=searchStop=new CancellationTokenSource();
        searchTask=Search(stop,keepSummary);
    }
    async Task Search(CancellationTokenSource stop,bool keepSummary)
    {
        var agent=WindowsUpdate.Current;bool microsoft=Settings.WindowsUpdateSource=="mu",offline=Settings.WindowsUpdateSource=="offline";searchingNow=true;string scanFile="";bool scanDownloaded=false;
        searching.Visibility=Visibility.Visible;searchBar.IsIndeterminate=true;Pulse(searchBar,true);if(!keepSummary)error.Visibility=Visibility.Collapsed;SearchError=null;
        searchText.Text=offline?"Checking the offline scan file…":microsoft?"Searching Microsoft Update…":"Searching Windows Update…";if(!keepSummary)status.Text=searchText.Text;UpdateActions();Changed?.Invoke();
        try
        {
            WuSearchResult result;
            if(offline)
            {
                // WU-08: the cab downloads as the user with a determinate bar, then the administrator session scans with it.
                var cab=await agent.UpdateOfflineCab((received,total)=>Dispatcher.InvokeAsync(()=>
                {
                    if(stop!=searchStop||disposed)return;
                    Pulse(searchBar,false);searchBar.IsIndeterminate=total<=0;searchBar.Maximum=100;searchBar.Value=total>0?received*100.0/total:0;
                    searchText.Text="Downloading the offline scan file… "+MainWindow.Fmt(received)+(total>0?" of "+MainWindow.Fmt(total):"");
                }),stop.Token);
                if(stop!=searchStop||disposed)return;
                searchBar.IsIndeterminate=true;Pulse(searchBar,true);searchText.Text="Scanning with the offline file in the administrator session…";if(!keepSummary)status.Text=searchText.Text;
                var scan=await agent.Run(new WuOperation("offline-search",[],Settings.WindowsUpdateSuperseded),null,stop.Token);
                if(scan.Cancelled||scan.Search==null)throw new OperationCanceledException();
                result=scan.Search;scanFile=$"Offline scan file of {cab.Published.ToLocalTime():d}";scanDownloaded=cab.Downloaded;
            }
            else
            {
                registered=await agent.MicrosoftUpdateRegistered(stop.Token);
                var source=microsoft&&registered?WuSource.MicrosoftUpdate:WuSource.WindowsUpdate;
                result=await agent.Search(source,Settings.WindowsUpdateSuperseded,stop.Token);
            }
            if(stop!=searchStop||disposed)return;
            found=result;searched=true;
            foreach(string id in chosen.Where(id=>!result.Available.Concat(result.Installed).Concat(result.Hidden).Any(u=>u.Id==id)).ToArray())chosen.Remove(id);
            searchText.Text="Reading the update history…";
            try{history=await agent.History(stop.Token);historyError=null;}
            catch(Exception failure)when(failure is IOException or UnauthorizedAccessException or InvalidOperationException){history=[];historyError=failure.Message;}
            if(stop!=searchStop||disposed)return;
            // WU-15: the tabs carry the counts; the footer keeps the source, when it searched and a short hint.
            if(!keepSummary)
            {
                var pills=new List<MaintenanceStatusBar.Pill>{new(offline?scanFile:microsoft&&registered?"Microsoft Update":"Windows Update","Accent")};
                if(scanDownloaded)pills.Add(new("Scan file downloaded now","Muted"));
                string searchedAt=$"Searched {DateTime.Now:t}";pills.Add(new(searchedAt,"Muted"));
                statusBar.Show(new(searchedAt,[..pills],offline&&!Settings.WindowsUpdateManual?"Turn on Manual download to fetch and install what the offline scan found.":
                    microsoft&&!registered?"Microsoft Update is not registered, so Windows Update was searched.":""));
            }
        }
        catch(OperationCanceledException){if(stop==searchStop&&!keepSummary)status.Text=searched?"Search stopped. The previous results stay listed.":"Search stopped.";}
        catch(Exception failure)when(failure is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException or TypeLoadException or System.Net.Http.HttpRequestException)
        {
            if(stop!=searchStop)return;
            int code=failure is WindowsUpdateException wu?wu.Code:failure.HResult;
            ShowError(offline?"Offline scan failed":"Windows Update search failed",failure is System.Net.Http.HttpRequestException?"The offline scan file could not be downloaded: "+failure.Message:failure is WindowsUpdateException?failure.Message:WindowsUpdateErrors.Describe(code)+(failure.Message.Length>0?" "+failure.Message:""));
            status.Text="Search failed.";
        }
        finally
        {
            if(stop==searchStop){searchingNow=false;searching.Visibility=Visibility.Collapsed;Pulse(searchBar,false);searchBar.IsIndeterminate=true;}
            if(!disposed){UpdateSource();Render();Changed?.Invoke();}
        }
        if(!disposed)await MeasureDownloads();
    }
    async Task MeasureDownloads()
    {
#if DEBUG
        if(DownloadsSizeForVerification is {} forced){downloadsSize=forced;UpdateActions();return;}
#endif
        downloadsSize=await Task.Run(CleanupReview.UpdateDownloadsSize);if(!disposed)UpdateActions();
    }
    // Only a failed search feeds the Maintenance card's error state; operation and policy errors stay on the page.
    void ShowError(string title,string text,bool search=true){if(search)SearchError=text;errorTitle.Text=title;errorText.Text=text;error.Visibility=Visibility.Visible;}
    static void Pulse(ProgressBar bar,bool on)=>bar.BeginAnimation(OpacityProperty,on&&Motion.On?new DoubleAnimation(.35,1,TimeSpan.FromSeconds(.7)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever}:null);

    void ShowTab(string name)
    {
        tab=name;HideReview();
        for(int i=0;i<Tabs.Length;i++){tabButtons[i].Tag=Tabs[i]==name?"on":null;AutomationProperties.SetItemStatus(tabButtons[i],Tabs[i]==name?"Selected":"");}
        Render();
    }

    WuUpdate[] Shown=>found==null?[]:tab switch{"Installed"=>found.Installed,"Hidden"=>found.Hidden,"History" or "Policies"=>[],_=>found.Available};
    IEnumerable<Row> VisibleRows()=>Shown.Select(u=>rows.GetValueOrDefault(u.Id)).Where(r=>r!=null);

    void Render()
    {
        if(found!=null)
        {
            tabCounts[0].Text=found.Available.Length.ToString("N0");tabCounts[1].Text=found.Installed.Length.ToString("N0");tabCounts[2].Text=found.Hidden.Length.ToString("N0");
        }
        tabCounts[3].Text=searched?history.Length.ToString("N0"):"";
        historyBar.Visibility=tab=="History"?Visibility.Visible:Visibility.Collapsed;
        list.Children.Clear();rows.Clear();policyCards.Clear();
        UpdateSource();RenderMode();
        if(tab=="History"){RenderHistory();return;}
        if(tab=="Policies"){RenderPolicies();return;}
        var shown=Shown;
        empty.Text=!searched?(Busy?"":"Not searched yet."):shown.Length>0?"":tab switch
        {
            "Installed"=>"Windows Update lists no installed updates.",
            "Hidden"=>"No hidden updates. Hide an available update to stop Windows offering it.",
            _=>"Windows is up to date: no updates are available."
        };
        empty.Visibility=empty.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        if(tab=="Available")
        {
            foreach(string group in WindowsUpdate.Groups)
            {
                var members=shown.Where(u=>u.Group==group).OrderByDescending(u=>u.Date).ToArray();if(members.Length==0)continue;
                var header=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(2,list.Children.Count==0?0:14,0,6)};
                var caption=new TextBlock{Text=group,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,8,0)};caption.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
                header.Children.Add(caption);header.Children.Add(Chip(members.Length.ToString("N0"),"Muted"));AutomationProperties.SetName(header,$"{group}: {members.Length}");
                list.Children.Add(header);
                foreach(var update in members)list.Children.Add(MakeRow(update).Root);
            }
        }
        else foreach(var update in shown.OrderByDescending(u=>u.Date))list.Children.Add(MakeRow(update).Root);
        UpdateActions();
    }

    Row MakeRow(WuUpdate update)
    {
        var row=new Row{Update=update};rows[update.Id]=row;
        var grid=new Grid();grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        row.Box=new CheckBox{VerticalAlignment=VerticalAlignment.Top,Margin=new(2,3,10,0),IsChecked=chosen.Contains(update.Id)};AutomationProperties.SetName(row.Box,"Select "+update.Title);
        row.Box.Checked+=(_,_)=>{chosen.Add(update.Id);UpdateActions();};row.Box.Unchecked+=(_,_)=>{chosen.Remove(update.Id);UpdateActions();};
        grid.Children.Add(row.Box);
        var body=new StackPanel();SetColumn(body,1);grid.Children.Add(body);
        var title=new TextBlock{Text=update.Title,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};title.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");body.Children.Add(title);
        row.Pills=new WrapPanel{Margin=new(0,4,0,0)};body.Children.Add(row.Pills);
        void Fact(string text){var t=new TextBlock{Text=text,FontSize=11,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,10,2)};t.SetResourceReference(TextBlock.ForegroundProperty,"Muted");row.Pills.Children.Add(t);}
        if(update.Kb.Length>0)Fact(update.Kb);
        string category=update.Classification.Length>0?update.Classification:update.Product;
        if(category.Length>0){var chip=Chip(category,"Muted");chip.ToolTip=update.Product.Length>0&&update.Product!=category?update.Product:null;row.Pills.Children.Add(chip);}
        if(update.MaxSize>0)Fact("Max size "+MainWindow.Fmt(update.MaxSize));
        if(update.Date is DateTime date)Fact(date.ToString("d"));
        foreach(var (text,tone,tip) in StatePills(update)){var pill=Chip(text,tone);pill.ToolTip=tip;row.Pills.Children.Add(pill);}
        row.Result=null;
        row.Progress=new Grid{Margin=new(0,6,0,0),Visibility=Visibility.Collapsed};row.Progress.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star),MaxWidth=320});row.Progress.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        row.Bar=new ProgressBar{Maximum=100,Height=4,VerticalAlignment=VerticalAlignment.Center};row.Phase=new TextBlock{FontSize=11,Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        row.Phase.SetResourceReference(TextBlock.ForegroundProperty,"Muted");SetColumn(row.Phase,1);row.Progress.Children.Add(row.Bar);row.Progress.Children.Add(row.Phase);body.Children.Add(row.Progress);
        if(update.Description.Length>0)body.ToolTip=update.Description;
        row.Root=new Border{Child=grid,Padding=new(10,8,10,8),Margin=new(0,0,0,4),CornerRadius=new(6),BorderThickness=new(1)};
        if(results.TryGetValue(update.Id,out var result))SetResult(row,result);
        row.Root.SetResourceReference(Border.BackgroundProperty,"Palette.0AFFFFFF");row.Root.SetResourceReference(Border.BorderBrushProperty,"CardBorder");
        AutomationProperties.SetName(row.Root,update.Title);
        return row;
    }
    // Downloaded Accent, Mandatory and Restart needed TransferWarn, Preview Muted; on Installed, Cannot be uninstalled Muted.
    internal static (string Text,string Tone,string Tip)[] StatePills(WuUpdate update)
    {
        var pills=new List<(string,string,string)>();
        if(!update.Installed&&update.Downloaded)pills.Add(("Downloaded","Accent","Already downloaded; installing starts at once"));
        if(update.Mandatory)pills.Add(("Mandatory","TransferWarn","Windows marks this update as mandatory"));
        if(!update.Installed&&update.Reboot)pills.Add(("Restart needed","TransferWarn","Windows needs a restart to finish installing it"));
        if(update.Beta||update.Title.Contains("Preview",StringComparison.OrdinalIgnoreCase))pills.Add(("Preview","Muted","A preview release, before the next regular update"));
        if(update.Installed&&!update.Uninstallable)pills.Add(("Cannot be uninstalled","Muted","Windows marks this update as permanent: combined servicing stack and cumulative packages, definitions and most drivers cannot be removed with wusa"));
        if(update.Hidden)pills.Add(("Hidden","Muted","Windows does not offer it until you unhide it"));
        return [..pills];
    }
    static (string Text,string Tone) ResultPill(WuItemResult result)=>result.Result switch
    {
        "Installed"=>("Installed","NetworkAllowed"),
        "FilesDownloaded"=>("Files downloaded","Accent"),
        "Skipped"=>("Skipped","TransferWarn"),
        "InstalledRestart"=>("Installed, restart needed","TransferWarn"),
        "Downloaded"=>("Downloaded","Accent"),
        "Hidden"=>("Hidden","Muted"),
        "Shown"=>("Unhidden","NetworkAllowed"),
        "Removed"=>("Removed","NetworkAllowed"),
        "RemovedRestart"=>("Removed, restart needed","TransferWarn"),
        "NotStarted"=>("Not started","Muted"),
        _=>("Failed","TransferError")
    };
    void SetResult(Row row,WuItemResult result)
    {
        if(row.Result!=null)row.Pills.Children.Remove(row.Result);
        var (text,tone)=ResultPill(result);row.Result=Chip(text,tone);row.ResultTone=tone;
        row.Result.ToolTip=result.Message.Length>0?result.Message:null;row.Pills.Children.Add(row.Result);
        var body=row.Root?.Child is Grid g?g.Children.OfType<StackPanel>().FirstOrDefault():null;
        if(row.Reason!=null){body?.Children.Remove(row.Reason);row.Reason=null;}
        if(result.Result is "Failed" or "Skipped"&&result.Message.Length>0&&body!=null)
        {
            row.Reason=new TextBlock{Text=result.Message,FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(0,4,0,0)};
            row.Reason.SetResourceReference(TextBlock.ForegroundProperty,result.Result=="Failed"?"TransferError":"TransferWarn");body.Children.Add(row.Reason);
        }
    }

    void RenderHistory()
    {
        list.Children.Clear();
        for(int i=0;i<historyFilters.Length;i++)historyFilterButtons[i].Tag=historyFilters[i]==historyFilter?"on":null;
        var shown=history.Where(h=>historyFilter=="All results"||h.Result==historyFilter);
        shown=(historySort,historyDescending) switch
        {
            ("Title",false)=>shown.OrderBy(h=>h.Title,StringComparer.CurrentCultureIgnoreCase),("Title",true)=>shown.OrderByDescending(h=>h.Title,StringComparer.CurrentCultureIgnoreCase),
            ("Result",false)=>shown.OrderBy(h=>h.Result),("Result",true)=>shown.OrderByDescending(h=>h.Result),
            (_,false)=>shown.OrderBy(h=>h.Date),_=>shown.OrderByDescending(h=>h.Date)
        };
        var entries=shown.ToArray();
        empty.Text=!searched?"Not searched yet.":historyError!=null?"The update history could not be read: "+historyError:entries.Length>0?"":history.Length==0?"Windows Update has no history on this PC.":"No entries with this result.";
        empty.Visibility=empty.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        if(entries.Length>0||history.Length>0)list.Children.Add(HistoryRow(null));
        foreach(var entry in entries)list.Children.Add(HistoryRow(entry));
        UpdateActions();
    }
    static readonly GridLength[] HistoryColumns=[new(140),new(1,GridUnitType.Star),new(96),new(84),new(178)];
    FrameworkElement HistoryRow(WuHistoryEntry entry)
    {
        var grid=new Grid{Margin=new(0,0,0,2)};foreach(var width in HistoryColumns)grid.ColumnDefinitions.Add(new(){Width=width});
        void Cell(FrameworkElement element,int column){SetColumn(element,column);grid.Children.Add(element);}
        if(entry==null)
        {
            string[] names=["Date","Title","KB","Operation","Result"];
            for(int i=0;i<names.Length;i++)
            {
                string name=names[i];bool sortable=name is "Date" or "Title" or "Result";
                var label=new TextBlock{Text=name+(historySort==name?historyDescending?" ▼":" ▲":""),FontWeight=FontWeights.SemiBold,Margin=new(4,0,8,4)};label.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
                if(!sortable){Cell(label,i);continue;}
                var button=new Button{Content=label,HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new(0),Cursor=System.Windows.Input.Cursors.Hand};button.SetResourceReference(StyleProperty,"Ghost");
                AutomationProperties.SetName(button,"Sort by "+name);button.Click+=(_,_)=>{historyDescending=historySort==name?!historyDescending:name=="Date";historySort=name;RenderHistory();};
                Cell(button,i);
            }
            return grid;
        }
        var border=new Border{Child=grid,Padding=new(0,6,0,6),BorderThickness=new(0,0,0,1)};border.SetResourceReference(Border.BorderBrushProperty,"CardBorder");
        TextBlock Text(string text,bool muted=false){var t=new TextBlock{Text=text,Margin=new(4,0,8,0),TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};t.SetResourceReference(TextBlock.ForegroundProperty,muted?"Muted":"Palette.E8EEF6");return t;}
        Cell(Text(entry.Date.ToString("g"),true),0);
        var title=new StackPanel{Margin=new(0)};var titleText=Text(entry.Title);titleText.ToolTip=entry.Title;title.Children.Add(titleText);
        if(entry.Result is "Failed" or "Succeeded with errors"&&entry.HResult!=0)
        {var why=new TextBlock{Text=WindowsUpdateErrors.Describe(entry.HResult),FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(4,2,8,0)};why.SetResourceReference(TextBlock.ForegroundProperty,entry.Result=="Failed"?"TransferError":"TransferWarn");title.Children.Add(why);}
        Cell(title,1);Cell(Text(entry.Kb,true),2);Cell(Text(entry.Operation,true),3);
        var pill=Chip(entry.Result,HistoryTone(entry.Result));pill.HorizontalAlignment=HorizontalAlignment.Left;pill.Margin=new(4,0,0,0);Cell(pill,4);
        AutomationProperties.SetName(border,$"{entry.Date:g} {entry.Title} {entry.Result}");
        return border;
    }
    internal static string HistoryTone(string result)=>result switch{"Succeeded"=>"NetworkAllowed","Succeeded with errors"=>"TransferWarn","Failed"=>"TransferError",_=>"Muted"};

    WuUpdate[] Chosen()=>found==null?[]:Shown.Where(u=>chosen.Contains(u.Id)).ToArray();
    void UpdateActions()
    {
        var picked=Chosen();bool idle=!Busy&&!disposed;bool available=tab=="Available",installed=tab=="Installed",hidden=tab=="Hidden",historyTab=tab=="History",policies=tab=="Policies";
        // WU-08: what the offline scan finds cannot be installed through Windows Update; Manual download fetches it instead.
        bool offline=Settings.WindowsUpdateSource=="offline",manualOn=Settings.WindowsUpdateManual;
        install.Visibility=download.Visibility=hide.Visibility=available&&!offline?Visibility.Visible:Visibility.Collapsed;
        downloadFiles.Visibility=installFolder.Visibility=available&&manualOn?Visibility.Visible:Visibility.Collapsed;
        unhide.Visibility=hidden&&!offline?Visibility.Visible:Visibility.Collapsed;uninstall.Visibility=installed?Visibility.Visible:Visibility.Collapsed;
        selectAll.Visibility=clear.Visibility=historyTab||policies?Visibility.Collapsed:Visibility.Visible;
        install.IsEnabled=download.IsEnabled=hide.IsEnabled=unhide.IsEnabled=downloadFiles.IsEnabled=idle&&picked.Length>0;installFolder.IsEnabled=idle;
        install.Content=picked.Length>1?$"Install {picked.Length} updates…":"Install selected…";
        // WU-05: Uninstall only when every checked update is removable.
        uninstall.IsEnabled=idle&&picked.Length>0&&picked.All(u=>u.Uninstallable&&u.Kb.StartsWith("KB",StringComparison.Ordinal)&&u.Kb.Length>2);
        uninstall.ToolTip=picked.Length>0&&!picked.All(u=>u.Uninstallable)?"Some selected updates cannot be uninstalled":"Remove the selected updates with Windows' own wusa";
        selectAll.IsEnabled=clear.IsEnabled=idle;searchAgain.IsEnabled=windowsSource.IsEnabled=microsoftSource.IsEnabled=offlineSource.IsEnabled=superseded.IsEnabled=manual.IsEnabled=!operating&&!policyBusy&&!disposed;
        register.IsEnabled=unregister.IsEnabled=idle;restartNow.IsEnabled=!operating;
        freeDownloads.Visibility=!policies&&!historyTab&&downloadsSize!=0?Visibility.Visible:Visibility.Collapsed;freeDownloads.IsEnabled=idle;
        freeDownloads.Content=downloadsSize is >0?$"Free {MainWindow.Fmt(downloadsSize.Value)} of update downloads…":"Free update downloads…";
    }

    void ShowReview(string op)
    {
        var picked=Chosen();if(picked.Length==0)return;pendingReview=op;
        reviewTitle.Text=op=="install"?$"Install {picked.Length:N0} update{(picked.Length==1?"":"s")}":$"Download {picked.Length:N0} update{(picked.Length==1?"":"s")} without installing";
        reviewRows.Children.Clear();
        foreach(var update in picked)
        {
            var line=new Grid{Margin=new(0,3,0,3)};line.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});line.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var name=new TextBlock{Text=update.Title,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,ToolTip=update.Title};name.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
            line.Children.Add(name);
            var facts=new WrapPanel{Margin=new(10,0,0,0)};SetColumn(facts,1);line.Children.Add(facts);
            void Fact(string text){var t=new TextBlock{Text=text,FontSize=11,Margin=new(0,0,10,0),VerticalAlignment=VerticalAlignment.Center};t.SetResourceReference(TextBlock.ForegroundProperty,"Muted");facts.Children.Add(t);}
            if(update.Kb.Length>0)Fact(update.Kb);Fact(update.MaxSize>0?"Max size "+MainWindow.Fmt(update.MaxSize):"Size not given");
            if(update.EulaRequired){var eula=Chip("License terms","TransferWarn");eula.ToolTip="Installing this update accepts its Microsoft license terms. Pathweft accepts them in the administrator session only when you continue.";facts.Children.Add(eula);}
            if(op=="install")facts.Children.Add(update.Reboot?Chip("Restart needed","TransferWarn"):Chip("No restart expected","Muted"));
            reviewRows.Children.Add(line);
        }
        long total=picked.Sum(u=>Math.Max(0,u.MaxSize));int eulas=picked.Count(u=>u.EulaRequired);
        reviewFacts.Children.Clear();reviewFacts.Children.Add(Chip($"Up to {MainWindow.Fmt(total)} to download","Accent"));
        if(eulas>0)reviewFacts.Children.Add(Chip($"{eulas:N0} with license terms","TransferWarn"));
        if(op=="install"&&picked.Any(u=>u.Reboot))reviewFacts.Children.Add(Chip("Restart needed","TransferWarn"));
        reviewGo.Content=op=="install"?(picked.Length==1?"Install 1 update":$"Install {picked.Length:N0} updates"):(picked.Length==1?"Download 1 update":$"Download {picked.Length:N0} updates");
        AutomationProperties.SetName(reviewGo,(string)reviewGo.Content);
        review.Visibility=Visibility.Visible;Changed?.Invoke();
    }
    void HideReview(){pendingReview=null;pendingFolder=null;review.Visibility=Visibility.Collapsed;reviewGo.Visibility=Visibility.Visible;reviewCancel.Content="Cancel";}

    void Uninstall()
    {
        var picked=Chosen();if(picked.Length==0||!picked.All(u=>u.Uninstallable))return;
        string names=string.Join("\n",picked.Take(8).Select(u=>"• "+u.Title))+(picked.Length>8?$"\n… and {picked.Length-8} more":"");
        bool yes;
#if DEBUG
        if(ConfirmForVerification!=null)yes=ConfirmForVerification("uninstall");else
#endif
        yes=MessageBox.Show(Window.GetWindow(this),$"Uninstall {picked.Length:N0} update{(picked.Length==1?"":"s")}?\n\n{names}\n\nWindows may need a restart to finish. Windows Update can offer them again later.",
            "Uninstall Windows updates",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
        if(yes)operationTask=RunOperation("uninstall",picked.Select(u=>u.Id).ToArray());
    }
    async Task Register(bool on)
    {
        var result=await RunOperation(on?"register":"unregister",[WindowsUpdate.MicrosoftUpdateService]);
        if(result!=null&&result.Items.All(i=>i.Result is "Registered" or "Unregistered")){registered=on;UpdateSource();StartSearch();}
    }

    internal async Task<WuOperationResult> RunOperation(string op,string[] ids)
    {
        if(Busy||disposed||ids.Length==0)return null;
        operating=true;var stop=operationStop=new CancellationTokenSource();
        var targets=ids.Select(id=>rows.GetValueOrDefault(id)).Where(r=>r!=null).ToArray();
        foreach(var row in targets){results.Remove(row.Update.Id);if(row.Result!=null){row.Pills.Children.Remove(row.Result);row.Result=null;}}
        string verb=op switch{"install"=>"Installing","install-folder"=>"Installing from the folder","download"=>"Downloading","hide"=>"Hiding","unhide"=>"Unhiding","uninstall"=>"Removing","register"=>"Registering Microsoft Update","unregister"=>"Unregistering Microsoft Update",_=>op};
        operation.Visibility=Visibility.Visible;overall.Value=0;overall.IsIndeterminate=true;Pulse(overall,true);overallStep.Text=$"0 / {ids.Length}";SetPhase("Waiting");error.Visibility=Visibility.Collapsed;
        overallText.Text="Waiting for the administrator session…";status.Text=verb+"…";UpdateActions();Changed?.Invoke();
        Row current=null;WuOperationResult result=null;
        void Report(WuProgress progress)
        {
            if(disposed)return;
            overall.IsIndeterminate=false;Pulse(overall,false);overall.Value=progress.Overall;overallStep.Text=$"{Math.Min(progress.Index+1,progress.Count)} / {progress.Count}";
            var row=rows.GetValueOrDefault(progress.Id);
            if(current!=null&&current!=row&&current.Progress.Visibility==Visibility.Visible&&current.Bar.Value>=100)current.Progress.Visibility=Visibility.Collapsed;
            current=row;
            string title=row?.Update.Title??progress.Id??"";
            SetPhase(progress.Phase,progress.Overall);overallText.Text=title;
            if(row!=null&&progress.Phase is "Downloading" or "Installing" or "Removing")
            {
                row.Progress.Visibility=Visibility.Visible;row.Bar.IsIndeterminate=progress.Phase=="Removing";row.Bar.Value=progress.Percent;
                row.Bar.SetResourceReference(Control.ForegroundProperty,progress.Phase=="Installing"?"NetworkAllowed":"Accent");
                row.Phase.Text=progress.Phase=="Removing"?"Removing…":$"{progress.Phase} {progress.Percent}%";
            }
        }
        try
        {
            var agent=WindowsUpdate.Current;
            result=await agent.Run(new WuOperation(op,ids),p=>Dispatcher.InvokeAsync(()=>Report(p)),stop.Token);
            await Dispatcher.InvokeAsync(()=>{});
            foreach(var item in result.Items){results[item.Id]=item;if(rows.TryGetValue(item.Id,out var row)){row.Progress.Visibility=Visibility.Collapsed;SetResult(row,item);}}
            Summarize(op,result);
            if(result.RestartNeeded){restartText.Text=$"Windows needs a restart to finish {result.Items.Count(i=>i.Result is "InstalledRestart" or "RemovedRestart"):N0} update{(result.Items.Count(i=>i.Result is "InstalledRestart" or "RemovedRestart")==1?"":"s")}.";restart.Visibility=Visibility.Visible;}
        }
        catch(OperationCanceledException){status.Text="Stopped before the administrator session started. Nothing changed.";}
        catch(Exception failure)when(failure is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            ShowError(verb+" failed",failure.Message,false);status.Text=failure.Message;
            foreach(var row in targets)row.Progress.Visibility=Visibility.Collapsed;
        }
        finally
        {
            operating=false;operation.Visibility=Visibility.Collapsed;Pulse(overall,false);operationStop=null;
            foreach(var row in targets)row.Progress.Visibility=Visibility.Collapsed;
            chosen.ExceptWith(result?.Items.Where(i=>i.Result!="Failed").Select(i=>i.Id)??[]);
            UpdateActions();Changed?.Invoke();
        }
        // Installs, removals and hiding move updates between the tabs: search again, keeping the result pills.
        if(result!=null&&op is not ("register" or "unregister")&&!disposed)StartSearch(keepSummary:true);
        return result;
    }
    void Summarize(string op,WuOperationResult result,string extra=null)
    {
        var pills=new List<MaintenanceStatusBar.Pill>();
        void Add(int count,string text,string tone){if(count>0)pills.Add(new($"{count:N0} {text}",tone));}
        var items=result.Items;
        Add(items.Count(i=>i.Result is "Installed" or "Removed" or "Hidden" or "Shown" or "Downloaded" or "FilesDownloaded" or "Registered" or "Unregistered"),
            op switch{"install" or "install-folder"=>"installed","download" or "manual"=>"downloaded","hide"=>"hidden","unhide"=>"unhidden","uninstall"=>"removed",_=>"done"},op is "download" or "manual"?"Accent":"NetworkAllowed");
        Add(items.Count(i=>i.Result is "InstalledRestart" or "RemovedRestart"),"need a restart","TransferWarn");
        Add(items.Count(i=>i.Result=="Skipped"),"skipped","TransferWarn");
        Add(items.Count(i=>i.Result=="Failed"),"failed","TransferError");
        Add(items.Count(i=>i.Result=="NotStarted"),"not started","Muted");
        // WU-15: pills only; Stopped is its own pill, the first failure an error callout titled with the update, the refusal its own chip.
        if(result.Cancelled)pills.Add(new("Stopped","Muted"));
        // WU-09: a folder with skipped or failed downloads is refused by Install from folder until they are downloaded again.
        if(op=="manual"&&items.Any(i=>i.Result is "Skipped" or "Failed" or "NotStarted"))pills.Add(new("Install from folder refused for this folder","TransferWarn"));
        if(items.FirstOrDefault(i=>i.Result=="Failed") is {} first)ShowError(first.Title.Length>0?first.Title:"An update failed",first.Message.Length>0?first.Message:"Windows Update reported a failure without a reason.",false);
        string text=string.Join(" · ",pills.Select(p=>p.Text));
        statusBar.Show(new(text.Length>0?text:"Nothing changed.",[..pills],extra??""));
    }
    void StopOperation()
    {
        if(operationStop==null)return;
        bool yes;
#if DEBUG
        if(ConfirmForVerification!=null)yes=ConfirmForVerification("stop");else
#endif
        yes=MessageBox.Show(Window.GetWindow(this),"Stop the Windows Update operation?\n\nWindows Update stops the update in progress where it safely can. Updates that already finished stay installed, downloaded or hidden.",
            "Stop Windows Update",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
        if(yes){overallText.Text="Stopping…";operationStop?.Cancel();}
    }
    void RestartNow()
    {
        bool yes;
#if DEBUG
        if(ConfirmForVerification!=null){ConfirmForVerification("restart");return;}
#endif
        yes=MessageBox.Show(Window.GetWindow(this),"Restart Windows now to finish the updates?\n\nSave your work in other apps first.","Restart Windows",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
        if(!yes)return;
        try{Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"shutdown.exe"),"/r /t 0"){UseShellExecute=false,CreateNoWindow=true});}
        catch(System.ComponentModel.Win32Exception failure){status.Text="Windows did not restart: "+failure.Message;}
    }

    // WU-07: one card per policy with its current state, a segmented choice, the recommendation and its reason, Apply and Restore.
    (string Edition,int Build,bool Home) Edition()
    {
#if DEBUG
        if(EditionForVerification is {} forced)return forced;
#endif
        return WindowsUpdatePolicies.Edition();
    }
    void RenderPolicies()
    {
        empty.Visibility=Visibility.Collapsed;
        var (edition,build,home)=Edition();
        // WU-15: edition and build as chips; each card's Original saved chip says what Restore returns.
        var head=new WrapPanel{Margin=new(2,0,0,8)};head.Children.Add(Chip(edition.Length>0?"Windows "+edition:"Windows","Muted"));head.Children.Add(Chip($"Build {build}","Muted"));
        AutomationProperties.SetName(head,$"Windows {edition} build {build}");list.Children.Add(head);
        Border Note(string text,string tone)
        {
            var body=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap};body.SetResourceReference(TextBlock.ForegroundProperty,tone);
            var note=new Border{Child=body,CornerRadius=new(8),BorderThickness=new(1),Padding=new(12,8,12,8),Margin=new(0,0,0,8)};Callout(note,tone);return note;
        }
        if(home)list.Children.Add(Note("Windows 11 Home ignores these policies: Pathweft can write them, but Windows Update follows them only on Pro, Education and Enterprise.","TransferWarn"));
        Dictionary<string,MaintenanceUndo> journal;
        try{journal=Maintenance.Undo(WindowsUpdatePolicies.Journal);}
        catch(Exception failure)when(failure is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {journal=null;list.Children.Add(Note("Pathweft's change journal cannot be read, so Restore is unavailable: "+failure.Message,"TransferError"));}
        foreach(var policy in WindowsUpdatePolicies.All)list.Children.Add(PolicyCard(policy,journal));
        UpdateActions();
    }
    Border PolicyCard(WuPolicy policy,Dictionary<string,MaintenanceUndo> journal)
    {
        var parts=policyCards[policy.Key]=new PolicyParts();
        WuPolicyState state;
        try{state=WindowsUpdatePolicies.Read(policy.Key,journal);}
        catch(Exception failure)when(failure is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {state=new(policy.Key,"unreadable",failure.Message,journal?.ContainsKey(WindowsUpdatePolicies.IdOf(policy.Key))==true);}
        string Label(string key)=>policy.Choices.FirstOrDefault(c=>c.Key==key)?.Label??(key=="custom"?"Custom value":"Cannot be read");
        // WU-11: a schedule is "scheduled:day:hour"; the buttons compare its first part.
        string current=state.State=="scheduled"?$"scheduled:{state.Day}:{state.Hour}":state.State;
        string pending=policyChoice.GetValueOrDefault(policy.Key)??current,pendingBase=pending.Split(':')[0];
        var body=new StackPanel();
        var top=new WrapPanel();body.Children.Add(top);
        var title=new TextBlock{Text=policy.Title,FontWeight=FontWeights.SemiBold,FontSize=14,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,10,2)};
        title.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");top.Children.Add(title);
        parts.Now=Chip("Now: "+Label(state.State),state.State==policy.Recommended?"NetworkAllowed":state.State is "custom" or "unreadable"?"TransferWarn":"Muted");
        parts.Now.ToolTip=state.Detail.Length>0?state.Detail:null;top.Children.Add(parts.Now);
        bool outside=!state.Saved&&(policy.Key=="settings"?state.Detail.Length>0:state.State!="default");
        if(state.Saved){parts.Saved=Chip("Original saved","Accent");parts.Saved.ToolTip="Pathweft saved the values from before its first change; Restore puts them back";}
        else if(outside){parts.Saved=Chip(Maintenance.OutsideState,"TransferWarn");parts.Saved.ToolTip="A policy is set, but not by Pathweft. Applying a state saves these values first, so Restore can put them back.";}
        if(parts.Saved!=null)top.Children.Add(parts.Saved);
        var description=new TextBlock{Text=policy.Description,TextWrapping=TextWrapping.Wrap,Margin=new(0,4,0,8)};description.SetResourceReference(TextBlock.ForegroundProperty,"Muted");body.Children.Add(description);
        parts.Choices=policy.Choices.Select(choice=>
        {
            var button=new Button{Content=choice.Label,ToolTip=choice.Tip,Tag=choice.Key==pendingBase?"on":null,IsEnabled=!Busy&&!disposed};
            AutomationProperties.SetName(button,policy.Title+": "+choice.Label);
            button.Click+=(_,_)=>{policyChoice[policy.Key]=choice.Key!="scheduled"?choice.Key:state.State=="scheduled"?current:"scheduled:0:3";Render();};
            return button;
        }).ToArray();
        var pill=Pill(parts.Choices);pill.HorizontalAlignment=HorizontalAlignment.Left;body.Children.Add(pill);
        if(policy.Key=="au"&&pendingBase=="scheduled")body.Children.Add(ScheduleRow(policy,pending,parts));
        var recommendation=new DockPanel{Margin=new(0,8,0,0)};
        parts.Recommended=Chip("Recommended: "+Label(policy.Recommended),"NetworkAllowed");parts.Recommended.VerticalAlignment=VerticalAlignment.Top;DockPanel.SetDock(parts.Recommended,Dock.Left);
        var reason=new TextBlock{Text=policy.Reason,TextWrapping=TextWrapping.Wrap,Margin=new(4,1,0,0)};reason.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        recommendation.Children.Add(parts.Recommended);recommendation.Children.Add(reason);body.Children.Add(recommendation);
        // WU-15: what is set now is a labelled field.
        parts.Detail=new TextBlock{FontSize=11,TextWrapping=TextWrapping.Wrap,Text=state.Detail};
        parts.Detail.SetResourceReference(TextBlock.ForegroundProperty,state.State=="unreadable"?"TransferError":"Palette.E8EEF6");
        if(state.Detail.Length>0)
        {
            var field=new DockPanel{Margin=new(0,6,0,0)};var name=new TextBlock{Text=state.State=="unreadable"?"Cannot be read":state.State=="scheduled"?"Schedule":"Registry value",FontSize=11,Width=110};
            name.SetResourceReference(TextBlock.ForegroundProperty,"Muted");DockPanel.SetDock(name,Dock.Left);field.Children.Add(name);field.Children.Add(parts.Detail);body.Children.Add(field);
        }
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,10,0,0)};
        bool valid=policy.Choices.Any(c=>c.Key==pendingBase);var (day,hour)=pendingBase=="scheduled"?WindowsUpdatePolicies.Schedule(pending):(0,3);
        parts.Apply=new Button{Content=pending!=current&&valid?"Apply: "+Label(pendingBase)+(pendingBase=="scheduled"?", "+WindowsUpdatePolicies.ScheduleText(day,hour).ToLowerInvariant():""):"Apply",MinHeight=30};
        parts.Restore=new Button{Content="Restore original",MinHeight=30,Margin=new(8,0,0,0)};
        parts.Apply.SetResourceReference(StyleProperty,"AuxiliaryAction");parts.Restore.SetResourceReference(StyleProperty,"AuxiliaryAction");
        AutomationProperties.SetName(parts.Apply,"Apply "+policy.Title);AutomationProperties.SetName(parts.Restore,"Restore "+policy.Title);
        parts.Apply.IsEnabled=!Busy&&!disposed&&state.State!="unreadable"&&pending!=current&&valid;
        parts.Restore.IsEnabled=!Busy&&!disposed&&state.Saved;
        parts.Apply.ToolTip="Set this policy in the administrator session; the first change saves the original values";
        parts.Restore.ToolTip=state.Saved?"Put back the values from before Pathweft's first change":"Nothing to restore: Pathweft has not changed this policy";
        parts.Apply.Click+=(_,_)=>policyTask=ChangePolicy(policy,"wu-policy",policy.Key+"="+pending);
        parts.Restore.Click+=(_,_)=>policyTask=ChangePolicy(policy,"restore",WindowsUpdatePolicies.IdOf(policy.Key));
        buttons.Children.Add(parts.Apply);buttons.Children.Add(parts.Restore);body.Children.Add(buttons);
        var card=new Border{Child=body,Padding=new(12,10,12,10),Margin=new(0,0,0,8),CornerRadius=new(8),BorderThickness=new(1)};
        card.SetResourceReference(Border.BackgroundProperty,"Palette.0AFFFFFF");card.SetResourceReference(Border.BorderBrushProperty,"CardBorder");
        AutomationProperties.SetName(card,policy.Title+" policy");
        return card;
    }
    // WU-11: the day and hour pickers of Install on a schedule.
    FrameworkElement ScheduleRow(WuPolicy policy,string pending,PolicyParts parts)
    {
        var (day,hour)=WindowsUpdatePolicies.Schedule(pending);
        var row=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,8,0,0)};
        TextBlock Caption(string text){var t=new TextBlock{Text=text,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,8,0)};t.SetResourceReference(TextBlock.ForegroundProperty,"Muted");return t;}
        parts.Day=new ComboBox{ItemsSource=WindowsUpdatePolicies.Days,SelectedIndex=day,MinWidth=130,IsEnabled=!Busy&&!disposed};
        parts.Hour=new ComboBox{ItemsSource=Enumerable.Range(0,24).Select(h=>$"{h:00}:00").ToArray(),SelectedIndex=hour,MinWidth=90,IsEnabled=!Busy&&!disposed};
        AutomationProperties.SetName(parts.Day,"Install day");AutomationProperties.SetName(parts.Hour,"Install hour");
        void Pick(){if(parts.Day.SelectedIndex<0||parts.Hour.SelectedIndex<0)return;policyChoice[policy.Key]=$"scheduled:{parts.Day.SelectedIndex}:{parts.Hour.SelectedIndex}";Render();}
        parts.Day.SelectionChanged+=(_,_)=>Pick();parts.Hour.SelectionChanged+=(_,_)=>Pick();
        row.Children.Add(Caption("Install on"));row.Children.Add(parts.Day);var at=Caption("at");at.Margin=new(10,0,8,0);row.Children.Add(at);row.Children.Add(parts.Hour);
        return row;
    }
    async Task ChangePolicy(WuPolicy policy,string action,string id)
    {
        if(Busy||disposed)return;
        policyBusy=true;error.Visibility=Visibility.Collapsed;status.Text=$"{policy.Title}: waiting for the administrator session…";Render();Changed?.Invoke();
        void Failed(string message){ShowError(policy.Title+" not changed",message,false);statusBar.Show(new(policy.Title+" not changed",[new("Failed","TransferError")],message));}
        try
        {
            var reply=await WindowsUpdatePolicies.Elevated(new(action,id,WindowsUpdatePolicies.Journal,null),CancellationToken.None);
            if(reply==null||!reply.Ok)Failed(reply?.Message??"The administrator session gave no answer.");
            else
            {
                policyChoice.Remove(policy.Key);string done=action=="restore"?"Original restored":"Policy set";
                statusBar.Show(new(policy.Title+": "+done.ToLowerInvariant(),[new(policy.Title,"Muted"),new(done,"NetworkAllowed")],""));
            }
        }
        catch(Exception failure)when(failure is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception or ArgumentException or OperationCanceledException)
        {Failed(failure.Message);}
        finally{policyBusy=false;if(!disposed){Render();Changed?.Invoke();}}
    }

    // WU-09: the folder dialog; DEBUG verification answers it instead.
    string PickFolder(string title)
    {
#if DEBUG
        if(FolderForVerification!=null)return FolderForVerification(title);
#endif
        var dialog=new Microsoft.Win32.OpenFolderDialog{Title=title};
        if(Settings.WindowsUpdateFolder.Length>0&&Directory.Exists(Settings.WindowsUpdateFolder))dialog.InitialDirectory=Settings.WindowsUpdateFolder;
        return dialog.ShowDialog(Window.GetWindow(this))==true?dialog.FolderName:null;
    }
    // Downloads each selected update's files as the user into <folder>\<KB>; the folder's download list records what was skipped or failed.
    async Task DownloadFiles()
    {
        var picked=Chosen();if(picked.Length==0||Busy||disposed)return;
        string folder=PickFolder("Choose the folder for the update files");if(folder==null)return;
        Settings.WindowsUpdateFolder=folder;Settings.Save();
        operating=true;var stop=operationStop=new CancellationTokenSource();error.Visibility=Visibility.Collapsed;
        foreach(var update in picked){results.Remove(update.Id);if(rows.TryGetValue(update.Id,out var old)&&old.Result!=null){old.Pills.Children.Remove(old.Result);old.Result=null;}}
        operation.Visibility=Visibility.Visible;overall.IsIndeterminate=false;Pulse(overall,false);overall.Value=0;overallStep.Text=$"0 / {picked.Length}";SetPhase("Downloading",0);
        overallText.Text="Update files";status.Text="Downloading update files…";UpdateActions();Changed?.Invoke();
        var items=new List<WuItemResult>();var downloaded=new List<string>();var skipped=new List<string>();var failed=new List<string>();string recordError=null;
        var agent=WindowsUpdate.Current;
        try
        {
            for(int i=0;i<picked.Length;i++)
            {
                var update=picked[i];var row=rows.GetValueOrDefault(update.Id);
                overallStep.Text=$"{i+1} / {picked.Length}";overall.Value=i*100.0/picked.Length;SetPhase("Downloading",overall.Value);overallText.Text=update.Title;
                if(stop.IsCancellationRequested){items.Add(new(update.Id,update.Title,"NotStarted",0,"Stopped before it started."));failed.Add(update.Title);continue;}
                var urls=(update.Files??[]).Where(url=>WindowsUpdate.FileFor(url)!=null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if(urls.Length==0){items.Add(new(update.Id,update.Title,"Skipped",0,"Windows Update gives no download address for this update; it installs only through Windows Update."));skipped.Add(update.Title);continue;}
                try
                {
                    string target=Path.Combine(folder,WindowsUpdate.FolderFor(update));Directory.CreateDirectory(target);
                    for(int j=0;j<urls.Length;j++)
                    {
                        int number=j+1;
                        if(row!=null){row.Progress.Visibility=Visibility.Visible;row.Bar.IsIndeterminate=false;row.Bar.Value=0;row.Bar.SetResourceReference(Control.ForegroundProperty,"Accent");row.Phase.Text=$"File {number} of {urls.Length}";}
                        await agent.DownloadFile(urls[j],Path.Combine(target,WindowsUpdate.FileFor(urls[j])),(received,total)=>Dispatcher.InvokeAsync(()=>
                        {
                            if(row==null||disposed)return;
                            int percent=total>0?(int)Math.Min(100,received*100/total):0;row.Bar.Value=percent;row.Phase.Text=$"File {number} of {urls.Length} · {percent}%";
                        }),stop.Token);
                        await Dispatcher.InvokeAsync(()=>{});
                    }
                    items.Add(new(update.Id,update.Title,"FilesDownloaded",0,$"{urls.Length:N0} file{(urls.Length==1?"":"s")} in {WindowsUpdate.FolderFor(update)}"));downloaded.Add(update.Title);
                }
                catch(OperationCanceledException){items.Add(new(update.Id,update.Title,"NotStarted",0,"Stopped while downloading; its files are incomplete."));failed.Add(update.Title);}
                catch(Exception failure)when(failure is IOException or System.Net.Http.HttpRequestException or UnauthorizedAccessException)
                {items.Add(new(update.Id,update.Title,"Failed",failure.HResult,failure.Message));failed.Add(update.Title);}
                finally{if(row!=null)row.Progress.Visibility=Visibility.Collapsed;}
            }
            overall.Value=100;
            try{WindowsUpdateFolder.Record(folder,downloaded,skipped,failed);}
            catch(Exception failure)when(failure is IOException or UnauthorizedAccessException){recordError="The folder's download list could not be written: "+failure.Message;}
            var result=new WuOperationResult([..items],false,stop.IsCancellationRequested);
            foreach(var item in items){results[item.Id]=item;if(rows.TryGetValue(item.Id,out var row))SetResult(row,item);}
            Summarize("manual",result,recordError);
        }
        finally
        {
            operating=false;operation.Visibility=Visibility.Collapsed;operationStop=null;
            chosen.ExceptWith(items.Where(i=>i.Result=="FilesDownloaded").Select(i=>i.Id));
            if(!disposed){foreach(var row in rows.Values)row.Box.IsChecked=chosen.Contains(row.Update.Id);UpdateActions();Changed?.Invoke();}
        }
    }
    // Install from folder: refused while the folder's download list has skipped or failed updates; otherwise a review card first.
    void ChooseInstallFolder()
    {
        if(Busy||disposed)return;
        string folder=PickFolder("Choose the folder with the update files");if(folder==null)return;
        Settings.WindowsUpdateFolder=folder;Settings.Save();error.Visibility=Visibility.Collapsed;HideReview();
        if(WindowsUpdateFolder.Incomplete(folder) is {} reason){ShowError("Install from folder refused",reason,false);status.Text="Install from folder refused.";Changed?.Invoke();return;}
        string[] files;
        try{files=WindowsUpdate.FolderFiles(folder);}
        catch(Exception failure)when(failure is IOException or UnauthorizedAccessException){ShowError("The folder cannot be read",failure.Message,false);return;}
        if(files.Length==0){ShowError("No update files in the folder","The folder holds no .msu, .cab, .msi or .exe update files.",false);status.Text="No update files in the folder.";return;}
        ShowFolderReview(folder,files);
    }
    // WU-15: the folder as a labelled path with Open folder, instead of a title cut off at its end.
    FrameworkElement FolderField(string folder)
    {
        var field=new DockPanel{Margin=new(0,0,0,6)};var name=new TextBlock{Text="Folder",Width=60,VerticalAlignment=VerticalAlignment.Center};name.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        var open=new Button{Content="Open folder",MinHeight=28,Margin=new(10,0,0,0)};open.SetResourceReference(StyleProperty,"AuxiliaryAction");AutomationProperties.SetName(open,"Open the update folder");
        open.Click+=(_,_)=>OpenFolder?.Invoke(folder);
        var path=new TextBlock{Text=folder,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,ToolTip=folder};path.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        DockPanel.SetDock(name,Dock.Left);DockPanel.SetDock(open,Dock.Right);field.Children.Add(name);field.Children.Add(open);field.Children.Add(path);return field;
    }
    static string FileKind(string file)=>Path.GetExtension(file).ToLowerInvariant() switch{".msu"=>"Update package · wusa",".cab"=>"Package · DISM",".msi"=>"Installer · msiexec",_=>"Program"};
    Grid ReviewLine(string name,out WrapPanel facts)
    {
        var line=new Grid{Margin=new(0,3,0,3)};line.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});line.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var text=new TextBlock{Text=name,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,ToolTip=name};text.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        line.Children.Add(text);facts=new WrapPanel{Margin=new(10,0,0,0)};SetColumn(facts,1);line.Children.Add(facts);return line;
    }
    static TextBlock ReviewFact(string text,string tone="Muted"){var t=new TextBlock{Text=text,FontSize=11,Margin=new(0,0,10,0),VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap,MaxWidth=420};t.SetResourceReference(TextBlock.ForegroundProperty,tone);return t;}
    void ShowFolderReview(string folder,string[] files)
    {
        pendingReview="install-folder";pendingFolder=folder;
        reviewTitle.Text=$"Install {files.Length:N0} update file{(files.Length==1?"":"s")}";
        reviewRows.Children.Clear();reviewRows.Children.Add(FolderField(folder));long total=0;
        foreach(string file in files)
        {
            var line=ReviewLine(Path.GetRelativePath(folder,file),out var facts);
            long size=0;try{size=new FileInfo(file).Length;}catch(IOException){}catch(UnauthorizedAccessException){}
            total+=size;facts.Children.Add(Chip(FileKind(file),"Muted"));facts.Children.Add(ReviewFact(MainWindow.Fmt(size)));
            reviewRows.Children.Add(line);
        }
        reviewFacts.Children.Clear();reviewFacts.Children.Add(Chip($"{MainWindow.Fmt(total)} in {files.Length:N0} file{(files.Length==1?"":"s")}","Accent"));
        var order=Chip("Silent, in this order","Muted");order.ToolTip="Each file installs silently in the administrator session, in the order listed";reviewFacts.Children.Add(order);
        reviewFacts.Children.Add(Chip("Restart may be needed","TransferWarn"));
        reviewGo.Content=files.Length==1?"Install 1 file":$"Install {files.Length:N0} files";AutomationProperties.SetName(reviewGo,(string)reviewGo.Content);
        reviewGo.Visibility=Visibility.Visible;reviewCancel.Content="Cancel";review.Visibility=Visibility.Visible;Changed?.Invoke();
    }
    async Task InstallFolder(string folder)
    {
        var result=await RunOperation("install-folder",[folder]);
        if(result!=null&&!disposed)ShowFolderResults(folder,result);
    }
    // After the run the review card lists each file's result and stays until Close.
    void ShowFolderResults(string folder,WuOperationResult result)
    {
        pendingReview=null;pendingFolder=null;reviewTitle.Text="Installed from folder";reviewRows.Children.Clear();reviewRows.Children.Add(FolderField(folder));
        foreach(var item in result.Items)
        {
            var line=ReviewLine(item.Id,out var facts);var (text,tone)=ResultPill(item);var pill=Chip(text,tone);pill.ToolTip=item.Message.Length>0?item.Message:null;facts.Children.Add(pill);
            if(item.Message.Length>0&&item.Result!="Installed")facts.Children.Add(ReviewFact(item.Message,item.Result=="Failed"?"TransferError":"Muted"));
            reviewRows.Children.Add(line);
        }
        int failedCount=result.Items.Count(i=>i.Result=="Failed");
        int installedCount=result.Items.Length-failedCount;reviewFacts.Children.Clear();
        // A results bar: installed in green, failed in red, with the legend as chips.
        var bar=new Grid{Width=160,Height=6,Margin=new(0,0,10,2),VerticalAlignment=VerticalAlignment.Center,ToolTip=$"{installedCount:N0} of {result.Items.Length:N0} installed"};
        foreach(var (count,tone) in new[]{(installedCount,"NetworkAllowed"),(failedCount,"TransferError")})
        {
            if(count==0)continue;bar.ColumnDefinitions.Add(new(){Width=new GridLength(count,GridUnitType.Star)});
            var part=new Border{CornerRadius=new(3),Margin=new(0,0,bar.ColumnDefinitions.Count==1&&failedCount>0&&installedCount>0?2:0,0)};part.SetResourceReference(Border.BackgroundProperty,tone);SetColumn(part,bar.ColumnDefinitions.Count-1);bar.Children.Add(part);
        }
        if(result.Items.Length>0)reviewFacts.Children.Add(bar);
        reviewFacts.Children.Add(Chip($"{installedCount:N0} installed","NetworkAllowed"));if(failedCount>0)reviewFacts.Children.Add(Chip($"{failedCount:N0} failed","TransferError"));
        if(result.RestartNeeded)reviewFacts.Children.Add(Chip("Restart needed","TransferWarn"));
        reviewGo.Visibility=Visibility.Collapsed;reviewCancel.Content="Close";review.Visibility=Visibility.Visible;Changed?.Invoke();
    }

    internal void Retire(){disposed=true;searchStop?.Cancel();operationStop?.Cancel();lenovoView?.Retire();}

#if DEBUG
    internal Func<string,bool> ConfirmForVerification;
    internal Task SearchTaskForVerification=>searchTask??Task.CompletedTask;
    internal void TabForVerification(string name)=>ShowTab(name);
    internal void SourceForVerification(string source)=>ChooseSource(source);
    internal void ChooseForVerification(params string[] ids){foreach(var row in rows.Values)row.Box.IsChecked=ids.Contains(row.Update.Id);}
    internal void ReviewForVerification(string op)=>ShowReview(op);
    internal void ConfirmReviewForVerification()=>reviewGo.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal void StopForVerification()=>StopOperation();
    internal void UninstallForVerification()=>Uninstall();
    internal Task RegisterForVerification(bool on)=>Register(on);
    static bool On(Button button)=>button.Visibility==Visibility.Visible&&button.IsEnabled;
    internal Task OperationTaskForVerification=>operationTask;
    internal void ActionForVerification(string name)=>actions.Children.OfType<Button>().First(b=>AutomationProperties.GetName(b)==name).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal void RestartForVerification()=>RestartNow();
    internal void HistoryFilterForVerification(string filter){historyFilter=filter;RenderHistory();}
    internal void HistorySortForVerification(string column){historyDescending=historySort==column?!historyDescending:column=="Date";historySort=column;RenderHistory();}
    internal string[] GroupHeadersForVerification=>list.Children.OfType<StackPanel>().Select(h=>AutomationProperties.GetName(h)).ToArray();
    internal string[] TabCountsForVerification=>tabCounts.Select(t=>t.Text).ToArray();
    // Every tab is shown whole: the strip got the width it asked for and no tab ends outside it.
    internal bool TabsFitForVerification=>System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(tabStrip).Width>=tabStrip.DesiredSize.Width-.5
        &&tabButtons.All(b=>b.IsVisible&&b.ActualWidth>0&&b.TransformToAncestor(tabStrip).Transform(new Point(b.ActualWidth,0)).X<=tabStrip.ActualWidth+.5);
    internal string RowReasonForVerification(string id)=>rows.TryGetValue(id,out var row)?row.Reason?.Text??"":"";
    internal string ActiveTabForVerification=>tab;
    internal string SourceTagForVerification=>lenovoSource.Tag as string=="on"?"lenovo":windowsSource.Tag as string=="on"?"wu":microsoftSource.Tag as string=="on"?"mu":offlineSource.Tag as string=="on"?"offline":"";
    internal LenovoUpdatesView LenovoViewForVerification=>lenovoView;
    internal bool LenovoSourceShownForVerification=>lenovoSource.Visibility==Visibility.Visible;
    internal Func<string,string> FolderForVerification;
    internal (string Edition,int Build,bool Home)? EditionForVerification;
    internal Task PolicyTaskForVerification=>policyTask;
    static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal void PolicyChooseForVerification(string key,string label)=>Click(policyCards[key].Choices.First(b=>(string)b.Content==label));
    internal Task PolicyApplyForVerification(string key){Click(policyCards[key].Apply);return policyTask;}
    internal Task PolicyRestoreForVerification(string key){Click(policyCards[key].Restore);return policyTask;}
    internal (string Now,string NowTone,string Saved,string SavedTone,string Pending,bool Apply,bool Restore,string Recommended,string Detail) PolicyCardForVerification(string key)
    {
        var parts=policyCards[key];static string Text(Border b)=>b==null?"":((TextBlock)b.Child).Text;
        return (Text(parts.Now),parts.Now.Tag as string,Text(parts.Saved),parts.Saved?.Tag as string??"",parts.Choices.FirstOrDefault(b=>b.Tag as string=="on")?.Content as string??"",
            parts.Apply.IsEnabled,parts.Restore.IsEnabled,Text(parts.Recommended),parts.Detail.Text);
    }
    internal string[] PolicyNotesForVerification=>list.Children.OfType<FrameworkElement>().Select(e=>e is TextBlock t?t.Text:e is Border{Child:TextBlock c}?c.Text:"").Where(t=>t.Length>0).ToArray();
    internal void ManualForVerification(bool on){manual.IsChecked=on;manual.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));}
    internal (bool Shown,bool Indeterminate,double Value,string Text) SearchBarForVerification=>(searching.Visibility==Visibility.Visible,searchBar.IsIndeterminate,searchBar.Value,searchText.Text);
    internal (bool Install,bool Hide,bool DownloadFilesShown,bool DownloadFiles,bool InstallFolderShown,bool InstallFolder) ManualActionsForVerification=>
        (install.Visibility==Visibility.Visible,hide.Visibility==Visibility.Visible,downloadFiles.Visibility==Visibility.Visible,On(downloadFiles),installFolder.Visibility==Visibility.Visible,On(installFolder));
    internal (bool Go,string Cancel) ReviewButtonsForVerification=>(reviewGo.Visibility==Visibility.Visible,reviewCancel.Content as string);
    internal (string Text,string Tone)[] PillsForVerification(string id)=>rows.TryGetValue(id,out var row)?row.Pills.Children.OfType<Border>().Select(b=>(((TextBlock)b.Child).Text,b.Tag as string)).ToArray():[];
    internal string FactsForVerification(string id)=>rows.TryGetValue(id,out var row)?string.Join(" | ",row.Pills.Children.OfType<TextBlock>().Select(t=>t.Text)):"";
    internal (bool Shown,double Value,string Phase,string Tone) RowProgressForVerification(string id)=>rows.TryGetValue(id,out var row)?(row.Progress.Visibility==Visibility.Visible,row.Bar.Value,row.Phase.Text,row.Bar.Foreground==TryFindResource("NetworkAllowed")?"NetworkAllowed":row.Bar.Foreground==TryFindResource("Accent")?"Accent":""):(false,0,"","");
    internal (bool Shown,double Value,string Step,string Text,string Phase,string Percent) OverallForVerification=>(operation.Visibility==Visibility.Visible,overall.Value,overallStep.Text,overallText.Text,
        phaseHost.Child is Border{Child:TextBlock phase}?phase.Text:"",overallPercent.Text);
    internal (string Text,string Tone)[] ModeForVerification=>modePill.Visibility!=Visibility.Visible?[]:modeChips.Children.OfType<Border>().Select(b=>(((TextBlock)b.Child).Text,b.Tag as string)).ToArray();
    internal void ModeClickForVerification()=>Click(modePill);
    internal long? DownloadsSizeForVerification;
    internal (bool Shown,string Text) FreeDownloadsForVerification=>(freeDownloads.Visibility==Visibility.Visible,freeDownloads.Content as string);
    internal void ScheduleForVerification(string key,int day,int hour){var parts=policyCards[key];parts.Day.SelectedIndex=day;policyCards[key].Hour.SelectedIndex=hour;}
    internal bool ScheduleShownForVerification(string key)=>policyCards[key].Day!=null;
    internal string ApplyLabelForVerification(string key)=>policyCards[key].Apply.Content as string;
    internal string FolderFieldForVerification=>reviewRows.Children.OfType<DockPanel>().Select(d=>d.Children.OfType<TextBlock>().Last().Text).FirstOrDefault()??"";
    internal (bool Shown,string Title,string[] Lines,string Total,string Go) ReviewCardForVerification=>(review.Visibility==Visibility.Visible,reviewTitle.Text,
        reviewRows.Children.OfType<Grid>().Select(g=>string.Join(" | ",new[]{((TextBlock)g.Children[0]).Text}.Concat(((WrapPanel)g.Children[1]).Children.OfType<FrameworkElement>().Select(e=>e is TextBlock t?t.Text:e is Border{Child:TextBlock c}?"["+c.Text+"]":"")))).ToArray(),
        string.Join(" · ",reviewFacts.Children.OfType<Border>().Select(b=>((TextBlock)b.Child).Text)),reviewGo.Content as string);
    internal (bool Shown,string Text,Brush Border) RestartBannerForVerification=>(restart.Visibility==Visibility.Visible,restartText.Text,restart.BorderBrush);
    internal (bool Shown,string Title,string Text,Brush Border) ErrorForVerification=>(error.Visibility==Visibility.Visible,errorTitle.Text,errorText.Text,error.BorderBrush);
    internal (bool Shown,string Text) SearchingForVerification=>(searching.Visibility==Visibility.Visible,searchText.Text);
    internal bool RegistrationShownForVerification=>registration.Visibility==Visibility.Visible;
    internal (bool Install,bool Download,bool Hide,bool Unhide,bool Uninstall) ActionsForVerification=>(On(install),On(download),On(hide),On(unhide),On(uninstall));
    internal string StatusForVerification=>status.Text;
    internal MaintenanceStatusBar.Shown SummaryForVerification=>statusBar.ForVerification();
    internal (string Date,string Title,string Result,string Tone,string Why)[] HistoryRowsForVerification=>list.Children.OfType<Border>().Select(b=>(Grid)b.Child).Select(g=>(
        ((TextBlock)g.Children[0]).Text,((TextBlock)((StackPanel)g.Children[1]).Children[0]).Text,((TextBlock)((Border)g.Children[4]).Child).Text,(string)((Border)g.Children[4]).Tag,
        ((StackPanel)g.Children[1]).Children.Count>1?((TextBlock)((StackPanel)g.Children[1]).Children[1]).Text:"")).ToArray();
    internal string EmptyForVerification=>empty.Visibility==Visibility.Visible?empty.Text:"";
#endif
}
