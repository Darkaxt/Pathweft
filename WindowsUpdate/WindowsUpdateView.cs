using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FileExplorer;

// #48 WU-01..WU-06: Maintenance → Windows Update. The page shows at once and searches afterwards; changes go through
// the administrator session's maintenance worker. Available, Installed and Hidden come from one search, History from WUA's history.
internal sealed class WindowsUpdateView : Grid
{
    internal event Action Changed;
    internal static readonly string[] Tabs=["Available","Installed","Hidden","History"];
    sealed class Row
    {
        internal WuUpdate Update;internal Border Root;internal CheckBox Box;internal WrapPanel Pills;internal Grid Progress;internal ProgressBar Bar;internal TextBlock Phase;
        internal Border Result;internal string ResultTone="";
    }
    readonly Button[] tabButtons=new Button[Tabs.Length];readonly TextBlock[] tabCounts=new TextBlock[Tabs.Length];
    readonly Button windowsSource=new(){Content="Windows Update"},microsoftSource=new(){Content="Microsoft Update"};
    readonly Button searchAgain=new(){Content="Search again",MinHeight=30,Margin=new(8,0,0,0)};
    readonly CheckBox superseded=new(){Content="Include superseded updates",VerticalAlignment=VerticalAlignment.Center,Margin=new(10,0,0,0)};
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
    readonly TextBlock reviewTotal=new(){VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
    readonly Button reviewGo=new(){MinHeight=32,Margin=new(10,0,0,0)},reviewCancel=new(){Content="Cancel",MinHeight=32,Margin=new(8,0,0,0)};
    // The running operation: a determinate overall bar with "i / N" and Stop.
    readonly Grid operation=new(){Margin=new(0,8,0,0),Visibility=Visibility.Collapsed};
    readonly ProgressBar overall=new(){Maximum=100,Height=6,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock overallStep=new(){Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center,FontSize=11};
    readonly TextBlock overallText=new(){Margin=new(0,4,0,0),TextTrimming=TextTrimming.CharacterEllipsis};
    readonly Button stopOperation=new(){Content="Stop",MinHeight=28,Margin=new(10,0,0,0)};
    readonly WrapPanel actions=new(){Margin=new(0,10,0,0)};
    readonly Button install=new(){Content="Install selected…"},download=new(){Content="Download only…"},hide=new(){Content="Hide"},unhide=new(){Content="Unhide"},
        uninstall=new(){Content="Uninstall…"},selectAll=new(){Content="Select all"},clear=new(){Content="Clear selection"},unregister=new(){Content="Unregister Microsoft Update"};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,0)};
    readonly MaintenanceStatusBar statusBar;
    readonly Dictionary<string,Row> rows=new();readonly HashSet<string> chosen=new();readonly Dictionary<string,WuItemResult> results=new();
    WuSearchResult found;WuHistoryEntry[] history=[];bool registered;string tab="Available",historyError;
    CancellationTokenSource searchStop,operationStop;Task searchTask,operationTask=Task.CompletedTask;bool searched,searchingNow,operating,disposed;string pendingReview;
    internal bool Busy=>searchingNow||operating;
    internal int AvailableCount=>found?.Available.Length??0;
    internal (string Group,int Count)[] GroupCounts=>found==null?[]:WindowsUpdate.Groups.Select(g=>(g,found.Available.Count(u=>u.Group==g))).Where(x=>x.Item2>0).ToArray();
    internal bool Searched=>searched;
    internal string SearchError{get;private set;}

    internal WindowsUpdateView()
    {
        RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=GridLength.Auto});
        // Row 0: tabs left; source, Search again and the superseded option right.
        var top=new DockPanel();
        var right=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};DockPanel.SetDock(right,Dock.Right);
        right.Children.Add(Pill(windowsSource,microsoftSource));right.Children.Add(searchAgain);right.Children.Add(superseded);
        AutomationProperties.SetName(windowsSource,"Search Windows Update");AutomationProperties.SetName(microsoftSource,"Search Microsoft Update");
        windowsSource.ToolTip="Updates for Windows, its drivers and Microsoft Defender";
        microsoftSource.ToolTip="Windows Update and updates for other Microsoft products, such as Office";
        windowsSource.Click+=(_,_)=>ChooseSource("wu");microsoftSource.Click+=(_,_)=>ChooseSource("mu");
        searchAgain.SetResourceReference(StyleProperty,"AuxiliaryAction");searchAgain.Click+=(_,_)=>StartSearch();
        superseded.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");superseded.IsChecked=Settings.WindowsUpdateSuperseded;
        superseded.ToolTip="Also list updates a newer update may already replace. Off by default.";
        superseded.Click+=(_,_)=>{Settings.WindowsUpdateSuperseded=superseded.IsChecked==true;Settings.Save();StartSearch();};
        var tabs=new Button[Tabs.Length];
        for(int i=0;i<Tabs.Length;i++)
        {
            string name=Tabs[i];var content=new StackPanel{Orientation=Orientation.Horizontal};content.Children.Add(new TextBlock{Text=name,VerticalAlignment=VerticalAlignment.Center});
            tabCounts[i]=new TextBlock{Margin=new(6,0,0,0),VerticalAlignment=VerticalAlignment.Center,Opacity=.8};content.Children.Add(tabCounts[i]);
            tabs[i]=tabButtons[i]=new Button{Content=content};AutomationProperties.SetName(tabButtons[i],name+" updates");tabButtons[i].Click+=(_,_)=>ShowTab(name);
        }
        top.Children.Add(right);var tabPill=Pill(tabs);tabPill.HorizontalAlignment=HorizontalAlignment.Left;top.Children.Add(tabPill);
        var head=new StackPanel();head.Children.Add(top);head.Children.Add(intro);intro.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        intro.Text="Windows Update as Windows sees it, without its Settings page: install, download only, hide or uninstall updates, and read the history. "+
            "Searching and the history are read as you; every change runs in Pathweft's administrator session.";
        Children.Add(head);
        // Row 1: the searching strip, the error callout, Microsoft Update registration and the restart banner.
        var banners=new StackPanel();SetRow(banners,1);Children.Add(banners);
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
        DockPanel.SetDock(reviewButtons,Dock.Right);reviewFoot.Children.Add(reviewButtons);reviewFoot.Children.Add(reviewTotal);reviewBody.Children.Add(reviewFoot);
        review.Child=reviewBody;review.SetResourceReference(Border.BackgroundProperty,"Palette.0AFFFFFF");review.SetResourceReference(Border.BorderBrushProperty,"CardBorder");
        reviewTotal.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        reviewGo.SetResourceReference(StyleProperty,"DialogPrimary");reviewCancel.SetResourceReference(StyleProperty,"AuxiliaryAction");
        reviewGo.Click+=(_,_)=>{string op=pendingReview;HideReview();if(op!=null)operationTask=RunOperation(op,Chosen().Select(u=>u.Id).ToArray());};reviewCancel.Click+=(_,_)=>HideReview();
        SetRow(review,3);Children.Add(review);
        // Row 4: the running operation.
        operation.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});operation.ColumnDefinitions.Add(new(){Width=GridLength.Auto});operation.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        operation.RowDefinitions.Add(new(){Height=GridLength.Auto});operation.RowDefinitions.Add(new(){Height=GridLength.Auto});
        SetColumn(overallStep,1);SetColumn(stopOperation,2);SetRow(overallText,1);SetColumnSpan(overallText,3);
        overallStep.SetResourceReference(TextBlock.ForegroundProperty,"Muted");overallText.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        System.Windows.Documents.Typography.SetNumeralAlignment(overallStep,FontNumeralAlignment.Tabular);
        operation.Children.Add(overall);operation.Children.Add(overallStep);operation.Children.Add(stopOperation);operation.Children.Add(overallText);
        stopOperation.SetResourceReference(StyleProperty,"AuxiliaryAction");stopOperation.Click+=(_,_)=>StopOperation();AutomationProperties.SetName(stopOperation,"Stop the Windows Update operation");
        SetRow(operation,4);Children.Add(operation);
        // Row 5: actions; row 6: the status bar with its result pills.
        foreach(var button in new[]{install,download,hide,unhide,uninstall,selectAll,clear,unregister})
        {button.MinHeight=32;button.Margin=new(0,0,8,6);button.SetResourceReference(StyleProperty,"AuxiliaryAction");AutomationProperties.SetName(button,(string)button.Content);actions.Children.Add(button);}
        install.ToolTip="Review the selected updates, then download and install them in the administrator session";
        download.ToolTip="Download the selected updates without installing them";
        hide.ToolTip="Hide the selected updates: Windows stops offering them until you unhide them";
        uninstall.ToolTip="Remove the selected updates with Windows' own wusa. Only updates Windows marks as removable can be selected together.";
        install.Click+=(_,_)=>ShowReview("install");download.Click+=(_,_)=>ShowReview("download");
        hide.Click+=(_,_)=>operationTask=RunOperation("hide",Chosen().Select(u=>u.Id).ToArray());unhide.Click+=(_,_)=>operationTask=RunOperation("unhide",Chosen().Select(u=>u.Id).ToArray());
        uninstall.Click+=(_,_)=>Uninstall();unregister.Click+=(_,_)=>_=Register(false);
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
    // Outlined, as the Maintenance chips: a filled chip in the warning colour leaves too little contrast for its label.
    internal static Border Chip(string text,string tone)
    {
        var label=new TextBlock{Text=text,FontSize=11,FontWeight=FontWeights.SemiBold};
        var chip=new Border{Child=label,CornerRadius=new(9),Padding=new(8,1,8,2),Margin=new(0,0,6,2),BorderThickness=new(1),VerticalAlignment=VerticalAlignment.Center,Tag=tone};
        chip.SetResourceReference(Border.BorderBrushProperty,tone);label.SetResourceReference(TextBlock.ForegroundProperty,tone);return chip;
    }

    // Opening the category searches once; Search again repeats it.
    internal void EnsureSearched(){if(!searched&&!Busy)StartSearch();}
    internal void StopSearch()=>searchStop?.Cancel();

    void ChooseSource(string source)
    {
        if(Settings.WindowsUpdateSource==source)return;
        Settings.WindowsUpdateSource=source;Settings.Save();UpdateSource();StartSearch();
    }
    void UpdateSource()
    {
        bool microsoft=Settings.WindowsUpdateSource=="mu";
        windowsSource.Tag=microsoft?null:"on";microsoftSource.Tag=microsoft?"on":null;
        registration.Visibility=microsoft&&searched&&!registered?Visibility.Visible:Visibility.Collapsed;
        registrationText.Text="Microsoft Update is not registered on this PC, so it offers nothing beyond Windows Update. Registering it adds updates for other Microsoft products.";
        unregister.Visibility=microsoft&&registered?Visibility.Visible:Visibility.Collapsed;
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
        var agent=WindowsUpdate.Current;bool microsoft=Settings.WindowsUpdateSource=="mu";searchingNow=true;
        searching.Visibility=Visibility.Visible;Pulse(searchBar,true);error.Visibility=Visibility.Collapsed;SearchError=null;
        searchText.Text=microsoft?"Searching Microsoft Update…":"Searching Windows Update…";if(!keepSummary)status.Text=searchText.Text;UpdateActions();Changed?.Invoke();
        try
        {
            registered=await agent.MicrosoftUpdateRegistered(stop.Token);
            var source=microsoft&&registered?WuSource.MicrosoftUpdate:WuSource.WindowsUpdate;
            var result=await agent.Search(source,Settings.WindowsUpdateSuperseded,stop.Token);
            if(stop!=searchStop||disposed)return;
            found=result;searched=true;
            foreach(string id in chosen.Where(id=>!result.Available.Concat(result.Installed).Concat(result.Hidden).Any(u=>u.Id==id)).ToArray())chosen.Remove(id);
            searchText.Text="Reading the update history…";
            try{history=await agent.History(stop.Token);historyError=null;}
            catch(Exception failure)when(failure is IOException or UnauthorizedAccessException or InvalidOperationException){history=[];historyError=failure.Message;}
            if(stop!=searchStop||disposed)return;
            if(!keepSummary)status.Text=$"{result.Available.Length:N0} available · {result.Installed.Length:N0} installed · {result.Hidden.Length:N0} hidden · searched {DateTime.Now:t}"+(microsoft&&!registered?" · Microsoft Update is not registered, Windows Update searched":"");
        }
        catch(OperationCanceledException){if(stop==searchStop&&!keepSummary)status.Text=searched?"Search stopped. The previous results stay listed.":"Search stopped.";}
        catch(Exception failure)when(failure is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException or TypeLoadException)
        {
            if(stop!=searchStop)return;
            int code=failure is WindowsUpdateException wu?wu.Code:failure.HResult;
            ShowError("Windows Update search failed",failure is WindowsUpdateException?failure.Message:WindowsUpdateErrors.Describe(code)+(failure.Message.Length>0?" "+failure.Message:""));
            status.Text="Search failed.";
        }
        finally
        {
            if(stop==searchStop){searchingNow=false;searching.Visibility=Visibility.Collapsed;Pulse(searchBar,false);}
            if(!disposed){UpdateSource();Render();Changed?.Invoke();}
        }
    }
    void ShowError(string title,string text){SearchError=text;errorTitle.Text=title;errorText.Text=text;error.Visibility=Visibility.Visible;}
    static void Pulse(ProgressBar bar,bool on)=>bar.BeginAnimation(OpacityProperty,on&&Motion.On?new DoubleAnimation(.35,1,TimeSpan.FromSeconds(.7)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever}:null);

    void ShowTab(string name)
    {
        tab=name;HideReview();
        for(int i=0;i<Tabs.Length;i++){tabButtons[i].Tag=Tabs[i]==name?"on":null;AutomationProperties.SetItemStatus(tabButtons[i],Tabs[i]==name?"Selected":"");}
        Render();
    }

    WuUpdate[] Shown=>found==null?[]:tab switch{"Installed"=>found.Installed,"Hidden"=>found.Hidden,"History"=>[],_=>found.Available};
    IEnumerable<Row> VisibleRows()=>Shown.Select(u=>rows.GetValueOrDefault(u.Id)).Where(r=>r!=null);

    void Render()
    {
        if(found!=null)
        {
            tabCounts[0].Text=found.Available.Length.ToString("N0");tabCounts[1].Text=found.Installed.Length.ToString("N0");tabCounts[2].Text=found.Hidden.Length.ToString("N0");
        }
        tabCounts[3].Text=searched?history.Length.ToString("N0"):"";
        historyBar.Visibility=tab=="History"?Visibility.Visible:Visibility.Collapsed;
        list.Children.Clear();rows.Clear();
        if(tab=="History"){RenderHistory();return;}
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
        if(result.Result=="Failed"&&result.Message.Length>0)
        {
            var reason=new TextBlock{Text=result.Message,FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(0,4,0,0)};reason.SetResourceReference(TextBlock.ForegroundProperty,"TransferError");
            if(row.Root?.Child is Grid g&&g.Children.OfType<StackPanel>().FirstOrDefault() is StackPanel body)body.Children.Add(reason);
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
        var picked=Chosen();bool idle=!Busy&&!disposed;bool available=tab=="Available",installed=tab=="Installed",hidden=tab=="Hidden",historyTab=tab=="History";
        install.Visibility=download.Visibility=hide.Visibility=available?Visibility.Visible:Visibility.Collapsed;
        unhide.Visibility=hidden?Visibility.Visible:Visibility.Collapsed;uninstall.Visibility=installed?Visibility.Visible:Visibility.Collapsed;
        selectAll.Visibility=clear.Visibility=historyTab?Visibility.Collapsed:Visibility.Visible;
        install.IsEnabled=download.IsEnabled=hide.IsEnabled=unhide.IsEnabled=idle&&picked.Length>0;
        install.Content=picked.Length>1?$"Install {picked.Length} updates…":"Install selected…";
        // WU-05: Uninstall only when every checked update is removable.
        uninstall.IsEnabled=idle&&picked.Length>0&&picked.All(u=>u.Uninstallable&&u.Kb.StartsWith("KB",StringComparison.Ordinal)&&u.Kb.Length>2);
        uninstall.ToolTip=picked.Length>0&&!picked.All(u=>u.Uninstallable)?"Some selected updates cannot be uninstalled":"Remove the selected updates with Windows' own wusa";
        selectAll.IsEnabled=clear.IsEnabled=idle;searchAgain.IsEnabled=windowsSource.IsEnabled=microsoftSource.IsEnabled=superseded.IsEnabled=!operating&&!disposed;
        register.IsEnabled=unregister.IsEnabled=idle;restartNow.IsEnabled=!operating;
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
        reviewTotal.Text=$"Up to {MainWindow.Fmt(total)} to download"+(eulas>0?$" · {eulas:N0} with license terms to accept":"")+(op=="install"&&picked.Any(u=>u.Reboot)?" · Windows will need a restart":"");
        reviewGo.Content=op=="install"?(picked.Length==1?"Install 1 update":$"Install {picked.Length:N0} updates"):(picked.Length==1?"Download 1 update":$"Download {picked.Length:N0} updates");
        AutomationProperties.SetName(reviewGo,(string)reviewGo.Content);
        review.Visibility=Visibility.Visible;Changed?.Invoke();
    }
    void HideReview(){pendingReview=null;review.Visibility=Visibility.Collapsed;}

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
        string verb=op switch{"install"=>"Installing","download"=>"Downloading","hide"=>"Hiding","unhide"=>"Unhiding","uninstall"=>"Removing","register"=>"Registering Microsoft Update","unregister"=>"Unregistering Microsoft Update",_=>op};
        operation.Visibility=Visibility.Visible;overall.Value=0;overall.IsIndeterminate=true;Pulse(overall,true);overallStep.Text=$"0 / {ids.Length}";
        overallText.Text="Waiting for the administrator session…";status.Text=verb+"…";UpdateActions();Changed?.Invoke();
        Row current=null;WuOperationResult result=null;
        void Report(WuProgress progress)
        {
            if(disposed)return;
            overall.IsIndeterminate=false;Pulse(overall,false);overall.Value=progress.Overall;overallStep.Text=$"{Math.Min(progress.Index+1,progress.Count)} / {progress.Count}";
            var row=rows.GetValueOrDefault(progress.Id);
            if(current!=null&&current!=row&&current.Progress.Visibility==Visibility.Visible&&current.Bar.Value>=100)current.Progress.Visibility=Visibility.Collapsed;
            current=row;
            string title=row?.Update.Title??"";
            overallText.Text=progress.Phase switch{"Finding"=>"Finding "+title,"Downloading"=>$"Downloading {title}",_=>$"{progress.Phase} {title}"};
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
            ShowError(verb+" failed",failure.Message);status.Text=failure.Message;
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
    void Summarize(string op,WuOperationResult result)
    {
        var pills=new List<MaintenanceStatusBar.Pill>();
        void Add(int count,string text,string tone){if(count>0)pills.Add(new($"{count:N0} {text}",tone));}
        var items=result.Items;
        Add(items.Count(i=>i.Result is "Installed" or "Removed" or "Hidden" or "Shown" or "Downloaded" or "Registered" or "Unregistered"),op switch{"install"=>"installed","download"=>"downloaded","hide"=>"hidden","unhide"=>"unhidden","uninstall"=>"removed",_=>"done"},op=="download"?"Accent":"NetworkAllowed");
        Add(items.Count(i=>i.Result is "InstalledRestart" or "RemovedRestart"),"need a restart","TransferWarn");
        Add(items.Count(i=>i.Result=="Failed"),"failed","TransferError");
        Add(items.Count(i=>i.Result=="NotStarted"),"not started","Muted");
        string text=string.Join(" · ",pills.Select(p=>p.Text))+(result.Cancelled?" · stopped":"");
        string note=items.FirstOrDefault(i=>i.Result=="Failed") is {} first?"First failure: "+(first.Title.Length>0?first.Title+": ":"")+first.Message:result.Cancelled?"Stopped; what finished stays done.":"";
        statusBar.Show(new(text.Length>0?text:"Nothing changed.",[..pills],note));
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

    internal void Retire(){disposed=true;searchStop?.Cancel();operationStop?.Cancel();}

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
    internal string ActiveTabForVerification=>tab;
    internal string SourceTagForVerification=>windowsSource.Tag as string=="on"?"wu":microsoftSource.Tag as string=="on"?"mu":"";
    internal (string Text,string Tone)[] PillsForVerification(string id)=>rows.TryGetValue(id,out var row)?row.Pills.Children.OfType<Border>().Select(b=>(((TextBlock)b.Child).Text,b.Tag as string)).ToArray():[];
    internal string FactsForVerification(string id)=>rows.TryGetValue(id,out var row)?string.Join(" | ",row.Pills.Children.OfType<TextBlock>().Select(t=>t.Text)):"";
    internal (bool Shown,double Value,string Phase,string Tone) RowProgressForVerification(string id)=>rows.TryGetValue(id,out var row)?(row.Progress.Visibility==Visibility.Visible,row.Bar.Value,row.Phase.Text,row.Bar.Foreground==TryFindResource("NetworkAllowed")?"NetworkAllowed":row.Bar.Foreground==TryFindResource("Accent")?"Accent":""):(false,0,"","");
    internal (bool Shown,double Value,string Step,string Text) OverallForVerification=>(operation.Visibility==Visibility.Visible,overall.Value,overallStep.Text,overallText.Text);
    internal (bool Shown,string Title,string[] Lines,string Total,string Go) ReviewCardForVerification=>(review.Visibility==Visibility.Visible,reviewTitle.Text,
        reviewRows.Children.OfType<Grid>().Select(g=>string.Join(" | ",new[]{((TextBlock)g.Children[0]).Text}.Concat(((WrapPanel)g.Children[1]).Children.OfType<FrameworkElement>().Select(e=>e is TextBlock t?t.Text:e is Border{Child:TextBlock c}?"["+c.Text+"]":"")))).ToArray(),reviewTotal.Text,reviewGo.Content as string);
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
