using System.IO;
using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Input;
using Microsoft.Win32;

namespace FileExplorer;

internal sealed class MaintenancePanel : Border,IAsyncDisposable
{
    internal event Action Back;
    internal event Action AnalysisChanged;
    internal bool Expanded {get;private set;}
    // MAINT-110 (owner 2026-12-17): Windows Update, Windows apps, then Cleanup, Startup, Services, Windows tweaks and Security check.
    internal static readonly string[] Categories=["Windows Update","Windows apps","Cleanup","Startup","Services","Windows tweaks","Security check"];
    static readonly Dictionary<string,string> TightLabels=new(){["Windows Update"]="Update",["Windows apps"]="Apps",["Cleanup"]="Clean",["Startup"]="Start",["Services"]="Services",["Windows tweaks"]="Tweaks",["Security check"]="Security"};
    readonly System.Windows.Controls.Primitives.UniformGrid cards=new(){Columns=7,Visibility=Visibility.Collapsed,Margin=new(0,10,0,0)};
    readonly Button[] cardButtons=new Button[Categories.Length];readonly TextBlock[] cardValues=new TextBlock[Categories.Length],cardSubtitles=new TextBlock[Categories.Length];int selectedCategory=Array.IndexOf(Categories,"Cleanup");
    readonly TextBlock[] cardLabels=new TextBlock[Categories.Length];
    // MAINT-85: the Windows apps card's installed apps per package manager.
    // MAINT-87/MAINT-89: every card's breakdown is a bar of proportional segments and a legend of as many parts as fit, then "+N more".
    internal readonly record struct CardPart(string Label,double Weight,string Short,string Value,string Brush,double Opacity);
    readonly Grid[] cardBars=new Grid[Categories.Length];readonly TextBlock[] cardLegends=new TextBlock[Categories.Length];readonly CardPart[][] cardParts=Enumerable.Range(0,Categories.Length).Select(_=>Array.Empty<CardPart>()).ToArray();
    // #48 WU-01: Windows Update is its own page in place of the table.
    readonly WindowsUpdateView updateView=new(){Visibility=Visibility.Collapsed};ScrollViewer pageScroll;
    // MAINT-104: Boot times above the Startup table.
    readonly BootTimesView bootTimes=new();
    internal WindowsUpdateView UpdateViewForVerification=>updateView;
    static readonly int AppsCard=Array.IndexOf(Categories,"Windows apps"),CleanupCard=Array.IndexOf(Categories,"Cleanup");
    TextBlock appsBreakdown=>cardLegends[AppsCard];Grid appsBar=>cardBars[AppsCard];string appsOptional="";string fullDescription="";
    internal static readonly double[] AppShades=[1,.72,.52,.38,.27,.19];
    internal static string ShortSource(string label)=>label switch{MaintenanceApps.Desktop=>"Desktop",MaintenanceApps.Store=>"Store",_=>label};
    internal FrameworkElement Cards=>cards;
    readonly ListView table=new(){SelectionMode=SelectionMode.Single,Background=Brushes.Transparent,BorderThickness=new(0)};
    readonly TextBlock title=new(){Text="Maintenance",FontSize=18,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis},status=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,0)},description=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,12)};
    readonly WrapPanel actions=new();readonly MaintenanceStatusBar statusBar;
    readonly Button change,protectedReview,restore,resetDefault,restorePoint,export,import,findLeftovers,openTweak,cancel,cleanAll,restoreCleaned,openLocation;
    // Windows apps (MAINT-32..36, MAINT-50..59): S47b inventory + package manager controller.
    readonly Dictionary<string,InstalledApp> apps=new();readonly Dictionary<string,(InstalledApp App,string State)> removedApps=new();readonly Dictionary<string,string> signatures=new();
    readonly WindowsAppsController packages;
    // Security check (MAINT-40/41): finding row -> Windows tweak changing the same value, and how the list was read.
    readonly Dictionary<string,string> securityTweaks=new();string securityAccess="";
    readonly Dictionary<string,CleanupReview> reviews=new();
    readonly Dictionary<string,MaintenanceClient> elevatedReviews=new();
    readonly Dictionary<string,MaintenanceRow> analyzedRows=new();
    readonly Dictionary<string,MaintenanceRow[]> loadedRows=new();
    readonly Dictionary<string,(string Property,ListSortDirection Direction)> sorts=new();
    readonly Dictionary<string,string> selections=new();
    readonly Dictionary<string,(string Search,string Group)> filterStates=new();
    readonly HashSet<string> visitedCategories=[];
    readonly Dictionary<string,(GridViewColumnHeader Header,TextBlock Arrow)> headers=new();
    readonly WrapPanel filters=new(){Margin=new(0,0,0,8)};
    readonly ComboBox groups=new(){MinWidth=170,MaxWidth=240,Margin=new(0,0,8,6)};
    // Windows tweaks only: Debloat, Privacy, Performance, Security or Personalize (MAINT-25).
    readonly ComboBox goals=new(){MinWidth=130,MaxWidth=200,Margin=new(0,0,8,6)};
    readonly TextBox search=new(){Tag="Search settings and effects",Width=240,MinHeight=32,Margin=new(0,0,8,6),Padding=new(10,5,10,5)};
    readonly Border explanation=new(){Padding=new(12),Margin=new(0,10,0,0),Visibility=Visibility.Collapsed};
    readonly TextBlock explanationTitle=new(){FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
    // The selected row's complete text, as the fields below show it.
    string explanationPlain="";
    readonly TextBlock sourceText=new(){Margin=new(0,6,0,0),TextWrapping=TextWrapping.Wrap};
    // MAINT-86/MAINT-88: the selected row's details as labelled fields with coloured chips, instead of one paragraph.
    readonly Grid detailFields=new(){Margin=new(0,8,0,0)};
    static string FieldText(FrameworkElement value)=>value switch
    {
        TextBox box=>box.Text,TextBlock text=>new System.Windows.Documents.TextRange(text.ContentStart,text.ContentEnd).Text,Border{Child:TextBlock chip}=>chip.Text,
        Panel panel=>string.Join(" ",panel.Children.OfType<FrameworkElement>().Select(FieldText).Where(x=>x.Length>0)),_=>""
    };
    internal (string Label,string Text)[] DetailFieldsForVerification=>detailFields.Children.OfType<TextBlock>().Where(t=>Grid.GetColumn(t)==0)
        .Select(t=>(t.Text,detailFields.Children.OfType<FrameworkElement>().Where(v=>Grid.GetColumn(v)==1&&Grid.GetRow(v)==Grid.GetRow(t)).Select(FieldText).FirstOrDefault()??"")).ToArray();
    internal (string Label,string Text)[] SecurityDetailForVerification=>DetailFieldsForVerification;
    internal Brush FieldForegroundForVerification(string label)=>detailFields.Children.OfType<TextBlock>().Where(t=>Grid.GetColumn(t)==0&&t.Text==label)
        .Select(t=>detailFields.Children.OfType<Control>().FirstOrDefault(v=>Grid.GetColumn(v)==1&&Grid.GetRow(v)==Grid.GetRow(t))?.Foreground).FirstOrDefault();
    internal bool RestoreEnabledForVerification=>restore.IsEnabled;
    internal string ExplanationTitleForVerification=>explanationTitle.Text;
    internal void ExplainForVerification(string category,MaintenanceRow row)
    {
        selectedCategory=Array.IndexOf(Categories,category);dismissedExplanation=null;table.ItemsSource=new[]{row};table.SelectedItem=row;Explain();
    }
    internal void SummaryForVerification(string category,MaintenanceRow[] rows)=>Summary(category,rows);
    // MAINT-97..99: Startup shows fixture rows; disposing puts back the category and rows that were there. Nothing is changed.
    internal IDisposable StartupRowsForVerification(MaintenanceRow[] rows)
    {
        int previous=selectedCategory;bool had=loadedRows.TryGetValue("Startup",out var old);
        selectedCategory=Array.IndexOf(Categories,"Startup");loadedRows["Startup"]=rows;Present(rows,false);UpdateActions();
        return new RestoreRows(()=>{if(had)loadedRows["Startup"]=old;else loadedRows.Remove("Startup");selectedCategory=previous;});
    }
    sealed class RestoreRows(Action undo):IDisposable{public void Dispose()=>undo();}
    internal void SelectForVerification(MaintenanceRow row){table.SelectedItem=table.Items.Cast<MaintenanceRow>().First(r=>r.Id==row.Id);UpdateActions();}
    internal string[] HeadersForVerification=>((GridView)table.View).Columns.Select(c=>AutomationProperties.GetName((DependencyObject)c.Header)).ToArray();
    internal int RowCountForVerification=>table.Items.Count;
    internal (string Value,string Subtitle,string Legend,int Segments,double Overflow,string ToolTip,bool BarShown,bool LegendShown) CardForVerification(string category)
    {
        int i=Array.IndexOf(Categories,category);
        return (cardValues[i].Text,cardSubtitles[i].Text,string.Concat(cardLegends[i].Inlines.OfType<System.Windows.Documents.Run>().Select(r=>r.Text)),cardBars[i].Children.Count,
            cardLegends[i].DesiredSize.Width-cardLegends[i].ActualWidth,cardButtons[i].ToolTip?.ToString()??"",cardBars[i].IsVisible,cardLegends[i].IsVisible);
    }
    internal int DetailLinksForVerification=>detailFields.Children.OfType<TextBlock>().Count(t=>Grid.GetColumn(t)==1&&t.Inlines.FirstInline is System.Windows.Documents.Hyperlink);
    readonly Button closeExplanation=new(){Content="\uE711",Width=28,Height=28,ToolTip="Close details (Esc)",VerticalAlignment=VerticalAlignment.Top,Margin=new(8,-6,-6,0)};
    string dismissedExplanation;
    bool updatingFilters;
    // Issue 124: the categories the overview has just read; the next Load uses its own category's rows from them once.
    readonly HashSet<string> overviewFresh=[];
    internal int AppReadsForVerification;
    CancellationTokenSource reading=new();Task work=Task.CompletedTask,hiding;bool busy,inspecting,cleaning,disposed,refreshPending,appsPending,analyzingAll;
    internal Task Ready=>work;
    internal string Category=>Categories[selectedCategory];
    internal ListView Rows=>table;
    internal string State=>status.Text;
#if DEBUG
    internal WindowsAppsController PackagesForVerification=>packages;
    internal ListView TableForVerification=>table;
    internal MaintenanceStatusBar StatusBarForVerification=>statusBar;
    internal void StatusForVerification(string text)=>status.Text=text;
    internal string CleanupSummaryForVerification=>cardValues[CleanupCard].Text;
    internal Func<int,Task> AnalyzeStepForVerification;
    internal bool CleanEnabledForVerification=>change.IsEnabled;
    internal string[] ActionLabelsForVerification=>actions.Children.OfType<Button>().Select(button=>button.Content as string).Where(label=>label!=null).ToArray();
    internal string[] VisibleActionsForVerification=>actions.Children.OfType<Button>().Where(button=>button.Visibility==Visibility.Visible).Select(button=>button.Content as string).Where(label=>label!=null).ToArray();
    internal void SelectCategoryForVerification(string category)=>cardButtons[Array.IndexOf(Categories,category)].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal void CancelForVerification()=>cancel.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal async Task CategoryForVerification(string category)
    {
        cardButtons[Array.IndexOf(Categories,category)].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Task observed;
        do{observed=work;await observed;}while(work!=observed);
    }
    internal async Task ClickForVerification(string label)
    {
        Button button=Buttons(this).Single(b=>Equals(b.Content,label));
        if(!button.IsEnabled)throw new InvalidOperationException("Disabled maintenance command: "+label);
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));await work;
    }
    internal void ImportForVerification(string file)=>SelectImported(file);
    internal void SearchForVerification(string text)=>search.Text=text;
    internal void GroupForVerification(string text)=>groups.SelectedItem=text;
    internal string ExplanationForVerification=>explanationPlain;
    internal bool ExplanationShownForVerification=>explanation.Visibility==Visibility.Visible;
    internal void CloseExplanationForVerification()=>closeExplanation.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal string[] UninstallResultsForVerification;
    internal static Func<string,bool> ContinueWithoutRestorePointForVerification;
    internal Task DoubleClickForVerification(DependencyObject source)
    {
        table.RaiseEvent(new MouseButtonEventArgs(InputManager.Current.PrimaryMouseDevice,0,MouseButton.Left){RoutedEvent=Control.MouseDoubleClickEvent,Source=source});
        return work;
    }
    static IEnumerable<Button> Buttons(DependencyObject parent)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {var child=VisualTreeHelper.GetChild(parent,i);if(child is Button button)yield return button;foreach(var nested in Buttons(child))yield return nested;}
    }
#endif
    internal MaintenancePanel()
    {
        SetResourceReference(StyleProperty,"StatCard");Padding=new Thickness(16,48,16,14);Visibility=Visibility.Collapsed;
        var grid=new Grid();grid.RowDefinitions.Add(new(){Height=GridLength.Auto});grid.RowDefinitions.Add(new());
        // Back to files is the window's caption button (issue 112), which calls GoBack.
        var heading=new DockPanel();heading.Children.Add(title);grid.Children.Add(heading);
        var content=new Grid{Margin=new(0,14,0,0)};Grid.SetRow(content,1);grid.Children.Add(content);
        var body=new Grid();foreach(var height in new[]{GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto,GridLength.Auto,GridLength.Auto,GridLength.Auto})body.RowDefinitions.Add(new(){Height=height});
        var scroll=pageScroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=body};content.Children.Add(scroll);
        content.Children.Add(updateView);updateView.Changed+=UpdateCard;updateView.OpenFolder+=path=>{Collapse();Back?.Invoke();OpenInFiles?.Invoke(path);};
        updateView.FreeDownloads+=()=>{selections["Cleanup"]="wu-downloads";cardButtons[CleanupCard].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));};
        packages=new WindowsAppsController(this,table);
        packages.InstalledChanged+=()=>ShowAppCounts(packages.InstalledEntries);
        onQueueChanged=()=>Dispatcher.InvokeAsync(()=>{if(!disposed&&!busy&&Category=="Windows apps"&&packages.IsLoaded&&loadedRows.TryGetValue(Category,out var shown))ShowRowCount(Category,shown);});
        packages.Queue.Changed+=onQueueChanged;
        var intro=new StackPanel();description.SetResourceReference(TextBlock.ForegroundProperty,"Muted");intro.Children.Add(description);intro.Children.Add(bootTimes);
        intro.Children.Add(packages.TopBar);intro.Children.Add(packages.WarningBanner);intro.Children.Add(packages.EmptyStateBanner);
        body.Children.Add(intro);
        groups.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(groups,"Maintenance category filter");
        goals.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(goals,"Windows tweak goal filter");
        search.SetResourceReference(StyleProperty,"PerformanceFilter");
        search.ToolTip="Search settings, effects or recommendations";AutomationProperties.SetName(search,"Search maintenance items");
        filters.Children.Add(groups);filters.Children.Add(goals);filters.Children.Add(search);var clear=new Button{Content="Clear",MinHeight=32};clear.SetResourceReference(StyleProperty,"AuxiliaryAction");clear.Click+=(_,_)=>{search.Clear();groups.SelectedIndex=0;goals.SelectedIndex=0;};filters.Children.Add(clear);intro.Children.Add(filters);
        search.TextChanged+=(_,_)=>FilterRows();groups.SelectionChanged+=(_,_)=>FilterRows();goals.SelectionChanged+=(_,_)=>FilterRows();
        explanation.SetResourceReference(BackgroundProperty,"Palette.0AFFFFFF");explanation.CornerRadius=new(8);
        // The title row with its close button stays fixed; only the text below scrolls, so the scrollbar never runs beside the button.
        var detail=new StackPanel();var titleRow=new DockPanel();DockPanel.SetDock(closeExplanation,Dock.Right);titleRow.Children.Add(closeExplanation);titleRow.Children.Add(explanationTitle);
        detail.Children.Add(detailFields);detail.Children.Add(sourceText);
        detailFields.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});detailFields.ColumnDefinitions.Add(new ColumnDefinition());
        closeExplanation.SetResourceReference(StyleProperty,"IconButton");AutomationProperties.SetName(closeExplanation,"Close details");
        // Dismissing hides only the details; the selection and its actions stay. Selecting another row shows them again.
        closeExplanation.Click+=(_,_)=>{dismissedExplanation=(table.SelectedItem as MaintenanceRow)?.Id;Explain();table.Focus();};
        table.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape&&explanation.Visibility==Visibility.Visible){closeExplanation.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));e.Handled=true;}
            else if(e.Key==Key.Enter&&Category=="Windows apps"&&table.SelectedItem is MaintenanceRow){dismissedExplanation=null;Explain();e.Handled=true;}
        };
        AutomationProperties.SetName(detailFields,"Selected maintenance assessment");
        var well=new DockPanel();DockPanel.SetDock(titleRow,Dock.Top);well.Children.Add(titleRow);
        well.Children.Add(new ScrollViewer{Content=detail,MaxHeight=184,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});explanation.Child=well;Grid.SetRow(explanation,2);body.Children.Add(explanation);
        table.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");VirtualizingPanel.SetIsVirtualizing(table,true);VirtualizingPanel.SetIsVirtualizingWhenGrouping(table,true);VirtualizingPanel.SetVirtualizationMode(table,VirtualizationMode.Recycling);ScrollViewer.SetCanContentScroll(table,true);
        VirtualizingPanel.SetScrollUnit(table,ScrollUnit.Pixel);VirtualizingPanel.SetCacheLengthUnit(table,VirtualizationCacheLengthUnit.Page);VirtualizingPanel.SetCacheLength(table,new VirtualizationCacheLength(1));
        Columns();
        var tableArea=new Grid();tableArea.ColumnDefinitions.Add(new(){Width=GridLength.Auto});tableArea.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        Grid.SetColumn(packages.FilterPane,0);Grid.SetColumn(table,1);tableArea.Children.Add(packages.FilterPane);tableArea.Children.Add(table);
        Grid.SetRow(tableArea,1);body.Children.Add(tableArea);AutomationProperties.SetName(table,"Maintenance items");
        table.AddHandler(GridViewColumnHeader.ClickEvent,new RoutedEventHandler((_,e)=>
        {
            if(e.OriginalSource is not GridViewColumnHeader {Tag:string property}||property.Length==0)return;
            if(Category=="Windows apps"&&packages.IsLoaded&&packages.HandleHeaderSort(property))return;
            var current=sorts.GetValueOrDefault(Category,("Name",ListSortDirection.Ascending));
            sorts[Category]=(property,current.Item1==property&&current.Item2==ListSortDirection.Ascending?ListSortDirection.Descending:ListSortDirection.Ascending);
            SortRows();
        }));
        var actionContainer=new StackPanel{Margin=new Thickness(0,12,0,0)};
        actionContainer.Children.Add(packages.ActionBar);actionContainer.Children.Add(actions);
        Grid.SetRow(actionContainer,3);body.Children.Add(actionContainer);
        Grid.SetRow(packages.QueuePanel,4);body.Children.Add(packages.QueuePanel);
        change=Button("Apply",Change);protectedReview=Button("Use administrator access",ReviewProtected);restore=Button("Restore",()=>Category=="Security check"?ApplySecurity("restore"):Apply("restore"));
        resetDefault=Button("Restore Windows default",()=>Apply("reset-default"));
        resetDefault.ToolTip="Remove the policy values this rule manages so Windows uses its default. The previous values are saved for Restore.";
        restorePoint=Button("Create restore point",()=>Apply("restore-point"));export=Button("Export selection…",Export);import=Button("Import selection…",Import);
        restorePoint.ToolTip="Create a Windows restore point. Administrator permission is required.";
        // MAINT-97: every leftover startup record at once; the cleaned ones leave the list and come back only through Restore cleaned.
        openLocation=new Button{Content="Open location",MinHeight=32,Margin=new(0,0,8,6),ToolTip="Show where this entry lives: the file in Pathweft, the key in Registry Editor, Task Scheduler or Startup apps"};
        openLocation.SetResourceReference(StyleProperty,"AuxiliaryAction");AutomationProperties.SetName(openLocation,"Open location");openLocation.Click+=(_,_)=>_=OpenLocation();
        cleanAll=Button("Clean all leftovers",()=>CleanLeftovers(AllLeftovers()));cleanAll.ToolTip="Remove every leftover startup record in the list. Each starts nothing; each is saved for Restore cleaned.";
        restoreCleaned=Button("Restore cleaned",RestoreLeftovers);restoreCleaned.ToolTip="Put back every leftover startup record Pathweft cleaned";
        findLeftovers=Button("Find leftovers…",FindLeftovers);findLeftovers.ToolTip="Look for folders, shortcuts and registry entries a removed app left behind";
        openTweak=new Button{Content="Open in Windows tweaks",MinHeight=32,Margin=new(0,0,8,6),ToolTip="Show the Pathweft Windows tweak that changes this setting"};
        openTweak.SetResourceReference(StyleProperty,"AuxiliaryAction");AutomationProperties.SetName(openTweak,"Open in Windows tweaks");openTweak.Click+=(_,_)=>OpenTweak();
        table.MouseDoubleClick+=(_,e)=>
        {
            if(busy||disposed||Category!="Startup"||e.ChangedButton!=MouseButton.Left||
                e.OriginalSource is not DependencyObject source||ItemsControl.ContainerFromElement(table,source) is not ListViewItem {Content:MaintenanceRow row}||
                table.SelectedItem is not MaintenanceRow selected||selected.Id!=row.Id)return;
            var action=row.State=="Enabled"?change:restore;
            if(action.IsEnabled){e.Handled=true;action.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));}
        };
        cancel=new Button{Content="Cancel",MinHeight=32,Margin=new(0,0,8,6)};cancel.SetResourceReference(StyleProperty,"AuxiliaryAction");
        cancel.Click+=(_,_)=>{reading.Cancel();status.Text="Cancelling…";};
        foreach(var button in new[]{change,cleanAll,restoreCleaned,openLocation,protectedReview,restore,resetDefault,restorePoint,export,import,findLeftovers,openTweak,cancel})actions.Children.Add(button);
        status.SetResourceReference(TextBlock.ForegroundProperty,"Muted");statusBar=new(status,(text,tone)=>{var pill=Chip(text,tone);pill.Tag=tone;return pill;});Grid.SetRow(statusBar.Root,5);body.Children.Add(statusBar.Root);
        Child=grid;table.SelectionChanged+=(_,_)=>{if(table.SelectedItem is MaintenanceRow row)selections[Category]=row.Id;Explain();UpdateActions();if(Category=="Windows apps")packages.RebuildActionBar();};
        var groupCaption=new FrameworkElementFactory(typeof(TextBlock));groupCaption.SetBinding(TextBlock.TextProperty,new Binding("Name"));groupCaption.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);groupCaption.SetValue(MarginProperty,new Thickness(8,12,0,6));groupCaption.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        table.GroupStyle.Add(new GroupStyle{HeaderTemplate=new DataTemplate{VisualTree=groupCaption}});
        for(int i=0;i<Categories.Length;i++)
        {
            int index=i;var stack=new StackPanel();var label=cardLabels[i]=new TextBlock{Text=Categories[i],FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis};label.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            cardValues[i]=new TextBlock{Text="—",FontSize=20,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis,MinHeight=27};
            cardSubtitles[i]=new TextBlock{Text=Categories[i]=="Cleanup"?"Review pending":Categories[i]=="Windows Update"?"Open to check":"Not checked",FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis};cardSubtitles[i].SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            stack.Children.Add(label);stack.Children.Add(cardValues[i]);stack.Children.Add(cardSubtitles[i]);
            cardBars[i]=new Grid{Height=4,Margin=new(0,6,0,4),Visibility=Visibility.Collapsed};
            cardLegends[i]=new TextBlock{FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis};cardLegends[i].SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            stack.Children.Add(cardBars[i]);stack.Children.Add(cardLegends[i]);cardLegends[i].SizeChanged+=(_,e)=>{if(e.WidthChanged)Legend(index);};
            var button=cardButtons[i]=new Button{Content=stack,MinHeight=84,Padding=new Thickness(12,9,14,9),Margin=new Thickness(0,0,i==Categories.Length-1?0:10,0),HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};button.SetResourceReference(StyleProperty,"PerformanceCard");AutomationProperties.SetName(button,Categories[i]+" maintenance");
            button.Click+=(_,_)=>
            {
                if(Categories[index]=="Windows Update"){OpenUpdates(index);return;}
                if(disposed||busy&&(!(inspecting||cleaning)||!loadedRows.ContainsKey(Categories[index])))return;
                if(Expanded)filterStates[Category]=(search.Text,groups.SelectedItem as string);
                bool switched=!Expanded||selectedCategory!=index;
                selectedCategory=index;Expanded=true;Visibility=Visibility.Visible;AnalysisChanged?.Invoke();
                if(switched)Motion.Swap(this);
                ShowPage(false);
                bool revisiting=!visitedCategories.Add(Category);
                if(loadedRows.TryGetValue(Category,out var cached))
                {
                    Present(cached);
                    // Issue 124: a click while busy only asks for the managers' lists if the running work does not bring them.
                    if(Category=="Windows apps"&&!packages.IsLoaded){if(!busy)Queue(Load,true);else appsPending=true;}
                    else if(!busy){ShowRowCount(Category,cached);if(revisiting)Queue(RefreshVisible,true);}else if(revisiting)refreshPending=true;
                    UpdateActions();
                }
                else
                {
                    Present([],false);status.Text="Loading "+Category+"…";Queue(Load,true);
                }
            };cards.Children.Add(button);
        }
        cards.SizeChanged+=(_,_)=>
        {
            bool tight=cards.ActualWidth<600,compact=cards.ActualWidth<900;
            for(int i=0;i<Categories.Length;i++){cardLabels[i].Text=tight?TightLabels[Categories[i]]:Categories[i];cardValues[i].FontSize=tight?11:compact?16:20;cardValues[i].MinHeight=compact?42:27;cardSubtitles[i].Visibility=compact?Visibility.Collapsed:Visibility.Visible;cardButtons[i].Padding=tight?new Thickness(6,9,6,9):new Thickness(12,9,14,9);cardButtons[i].Margin=new(0,0,i==Categories.Length-1?0:tight?4:10,0);}
            // The bar stays when the cards are compact; only the legend gives way.
            for(int i=0;i<Categories.Length;i++){cardLegends[i].Visibility=compact?Visibility.Collapsed:Visibility.Visible;cardBars[i].Visibility=cardParts[i].Length==0?Visibility.Collapsed:Visibility.Visible;}
        };
        void Fit()
        {
            double minTable = Category == "Windows apps" ? 340 : 220;
            body.Height=Math.Max(scroll.ActualHeight,intro.ActualHeight+explanation.ActualHeight+actions.ActualHeight+packages.ActionBar.ActualHeight+packages.QueuePanel.ActualHeight+status.ActualHeight+minTable);
        }
        table.SizeChanged+=(_,e)=>{if(e.WidthChanged)FitWhy();};
        SizeChanged+=(_,_)=>{Presentation();Fit();};scroll.SizeChanged+=(_,_)=>Fit();actions.SizeChanged+=(_,_)=>Fit();explanation.SizeChanged+=(_,_)=>Fit();
        packages.TopBar.SizeChanged+=(_,_)=>Fit();packages.ActionBar.SizeChanged+=(_,_)=>Fit();packages.QueuePanel.SizeChanged+=(_,_)=>Fit();
        UpdateActions();
    }
    Button Button(string label,Func<Task> action,bool inspect=false)
    {
        var button=new Button{Content=label,MinHeight=32,Margin=new(0,0,8,6)};button.SetResourceReference(StyleProperty,"AuxiliaryAction");AutomationProperties.SetName(button,label);
        button.Click+=(_,_)=>Queue(action,inspect);return button;
    }
    void Queue(Func<Task> action,bool inspect=false)
    {
        if(disposed||busy)return;
        if(reading.IsCancellationRequested){reading.Dispose();reading=new();}
        work=Run(action);
        async Task Run(Func<Task> call)
        {
            busy=true;inspecting=inspect;UpdateActions();try{await call();}
            catch(OperationCanceledException){status.Text="Cancelled. Completed actions remain listed; unprocessed files are unchanged.";}
            catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or System.Security.SecurityException or JsonException)
            {status.Text=ex.Message;}
            finally
            {
                busy=false;inspecting=false;UpdateActions();
                bool apps=appsPending;appsPending=false;
                if(refreshPending){refreshPending=false;if(!disposed&&Expanded&&!reading.IsCancellationRequested)Queue(RefreshVisible,true);}
                else if(apps&&!disposed&&Expanded&&!reading.IsCancellationRequested&&Category=="Windows apps"&&!packages.IsLoaded)Queue(Load,true);
            }
        }
    }
    async Task RefreshVisible()
    {
        string category=Category;
        await Load();
        if(category=="Cleanup")await AnalyzeAll();
    }
    async Task Load()
    {
        reading.Token.ThrowIfCancellationRequested();string category=Category;
        if(category=="Windows Update")return;
        status.Text="Reading Windows state…";
        if(category=="Windows apps")packages.StartPrefetch(reading.Token); // MAINT-66: managers list alongside the Windows scan
        MaintenanceRow[] rows=overviewFresh.Contains(category)?loadedRows.GetValueOrDefault(category):null;overviewFresh.Clear();
        if(rows!=null){}
        else if(category=="Windows apps")rows=await ReadApps();
        else if(category=="Security check")rows=await ReadSecurity();
        else rows=await Task.Run(()=>Maintenance.Read(category,reading.Token),reading.Token);
        if(disposed)return;
        loadedRows[category]=rows;
        if(category!=Category)return;
        Present(rows);
        if(category=="Windows apps"){status.Text="Checking package managers for updates…";await packages.LoadAllAsync(apps.Values.ToArray(),reading.Token);}
        ShowRowCount(category,rows);
    }
    async Task<MaintenanceRow[]> ReadApps()
    {
        AppReadsForVerification++;
        var found=await Task.Run(()=>MaintenanceApps.Read(reading.Token),reading.Token);
        apps.Clear();foreach(var app in found)apps[app.Id]=app;
        foreach(string id in removedApps.Keys.Where(apps.ContainsKey).ToArray())removedApps.Remove(id);
        return found.Select(a=>a.Row()).Concat(removedApps.Values.Select(r=>r.App.Row(r.State))).ToArray();
    }
    // Uses the approved administrator session when there is one; otherwise reads as the user. Never asks for elevation.
    async Task<MaintenanceRow[]> ReadSecurity()
    {
        SecurityFinding[] findings=null;securityAccess="Read as the signed-in user; values only administrators can read are marked.";
        if(AdministratorSession.Available)
        {
            try
            {
                await using var client=new MaintenanceClient();
                var reply=await client.Start(new("security-check","",Maintenance.Journal,null),true,reading.Token);
                if(reply.Ok){findings=JsonSerializer.Deserialize<SecurityFinding[]>(reply.Message);securityAccess="Read with the administrator access approved when Pathweft started.";}
            }
            catch(Exception error)when(error is IOException or InvalidDataException or JsonException or System.ComponentModel.Win32Exception or ObjectDisposedException)
            {securityAccess="The administrator session could not read the list ("+error.Message+"); read as the signed-in user instead.";}
        }
        findings??=await Task.Run(()=>MaintenanceSecurity.Check(reading.Token),reading.Token);
        await Task.Run(MaintenanceSecurity.LoadDescriptions,reading.Token);
        var tweakRows=loadedRows.GetValueOrDefault("Windows tweaks")??await Task.Run(()=>Maintenance.Read("Windows tweaks",reading.Token),reading.Token);
        var values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var tweak in tweakRows)foreach(var edit in Maintenance.TweakEdits(tweak.Id))
            values.TryAdd((edit.Hive=="HKEY_LOCAL_MACHINE"?"HKLM:\\":"HKCU:\\")+edit.Path+"\\"+edit.Name,tweak.Id);
        securityTweaks.Clear();var rows=findings.Select(SecurityRow).ToArray();
        foreach(var (row,finding) in rows.Zip(findings))if(values.TryGetValue(finding.Target,out var id))securityTweaks[row.Id]=id;
        return rows;
    }
    internal static MaintenanceRow SecurityRow(SecurityFinding f)
    {
        string current=f.WindowsDefault?f.Current+" (Windows default)":f.Current,expected=f.Operator=="="?f.Recommended:f.Operator+" "+f.Recommended;
        string group=f.Result==MaintenanceSecurity.NotMet?f.Severity+" · not met":f.Result==MaintenanceSecurity.Met?"Met":"Not checked";
        // MAINT-90: a not-met registry recommendation can be applied; services, tasks, Defender and BitLocker stay read-only.
        bool applicable;try{applicable=f.Result==MaintenanceSecurity.NotMet&&MaintenanceSecurity.Applicable(MaintenanceSecurity.RuleAt(f.Line));}catch(Exception error)when(error is ArgumentException or IOException){applicable=false;}
        return new("security:"+f.Line,f.Name,"Machine",f.Result,$"{f.Target}\nRecommended {f.Operator} {f.Recommended} · current {current} · severity {f.Severity} · HardeningKitty {f.Id}",
            Type:f.Category,CanChange:applicable,Group:group,Guidance:MaintenanceSecurity.Reason(f.Id),Source:"https://github.com/scipag/HardeningKitty",RuleId:f.Id,Current:current,Expected:expected);
    }
    // High, Medium and Low not met, then Met, then Not checked (MAINT-41).
    sealed class SecurityGroups : System.Collections.IComparer
    {
        internal static readonly SecurityGroups Order=new();
        static int Rank(object group)=>((group as CollectionViewGroup)?.Name as string) switch{"High · not met"=>0,"Medium · not met"=>1,"Low · not met"=>2,"Met"=>3,_=>4};
        public int Compare(object x,object y)=>Rank(x).CompareTo(Rank(y));
    }
    void OpenTweak()
    {
        if(busy||table.SelectedItem is not MaintenanceRow row||!securityTweaks.TryGetValue(row.Id,out var id))return;
        int index=Array.IndexOf(Categories,"Windows tweaks");selections[Categories[index]]=id;filterStates[Categories[index]]=("",null);goals.SelectedIndex=0;
        cardButtons[index].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        if(table.SelectedItem!=null)table.ScrollIntoView(table.SelectedItem);
    }
    internal static string WindowsAppsStatus(int count,int done,int failed)=>
        $"{count:N0} items · "+(done==0?"no changes made":$"{done:N0} change{(done==1?"":"s")} made")+(failed>0?$" · {failed:N0} failed":"");
    void ShowRowCount(string category,MaintenanceRow[] rows)
    {
        if(category=="Security check")
        {
            int saved;try{saved=Maintenance.Undo().Keys.Count(k=>k.StartsWith("security:",StringComparison.Ordinal));}catch(Exception error)when(error is IOException or JsonException or UnauthorizedAccessException){saved=0;}
            status.Text=$"{rows.Length:N0} items · {rows.Count(r=>r.State==MaintenanceSecurity.NotMet):N0} not met · {rows.Count(r=>r.CanChange):N0} can be applied here"+(saved>0?$" · {saved:N0} applied, can be restored":"");return;
        }
        if(category=="Windows apps"&&rows.Length>0)
        {
            var items=packages.Queue.Items;
            status.Text=WindowsAppsStatus(rows.Length,items.Count(i=>i.State is PackageQueueState.Succeeded or PackageQueueState.RestartRequired),items.Count(i=>i.State==PackageQueueState.Failed));return;
        }
        int assessed=rows.Count(r=>MaintenanceGuidance.Describe(category,r).Recommendation!="Not assessed");
        status.Text=rows.Length==0?"No items found.":$"{rows.Length:N0} items · no changes made"+(category=="Windows tweaks"?$" · {assessed:N0} with guidance":"");
    }
    void Present(MaintenanceRow[] rows,bool updateSummary=true)
    {
        string category=Category;
        updatingFilters=true;search.Text=filterStates.GetValueOrDefault(category).Search??"";updatingFilters=false;
        Columns();
        fullDescription=category switch
        {
            "Cleanup"=>"Categories are reviewed automatically. Select a result to clean temporary files or remove obsolete package versions. Packages in use are preserved.",
            "Startup"=>"Run keys, startup folders, startup and logon tasks, packaged apps and automatic services. Leftover and Target missing entries start nothing: Clean all removes or disables them. Disable and Clean save the original state for Restore.",
            "Services"=>"Review each service before changing it. Stop and disable saves the actual startup configuration. Restore returns that configuration without starting the service.",
            "Windows tweaks"=>"Apply individual Windows settings. Restore uses the exact saved original values. Some changes take effect after sign-out or restart.",
            "Security check"=>SecurityDescription(),
            _=>WindowsAppsDescription(packages.ActiveTab)
        };
        Presentation();
        packages.SetVisible(category=="Windows apps");
        if(category=="Cleanup")rows=rows.Select(r=>analyzedRows.GetValueOrDefault(r.Id,r)).ToArray();
        SetRows(rows);if(updateSummary)Summary(category,rows);
        if(category=="Windows apps"&&packages.IsLoaded)packages.RenderCurrentTab();
    }
    internal void RefreshWindowsAppsChrome()
    {
        if(Category!="Windows apps")return;
        fullDescription=WindowsAppsDescription(packages.ActiveTab);
        Presentation();
        UpdateActions();
    }
    static string WindowsAppsDescription(WindowsAppsTab tab)=>tab switch
    {
        WindowsAppsTab.Discover=>"Search and install packages across detected package managers. Review options before installing.",
        WindowsAppsTab.Updates=>"Available package updates across detected managers. Forked and ignored packages are excluded automatically.",
        _=>"Discover, update and uninstall programs, Store apps and package-manager apps on this PC. Uninstall runs each app's own uninstaller; Find leftovers checks what a removed app left behind."
    };
    static string SecurityDescription()
    {
        int skipped;try{skipped=MaintenanceSecurity.NotEvaluatedCount.Value;}catch(FileNotFoundException){skipped=0;}
        return "Compares this PC with the HardeningKitty machine list (scip ag). Select one or more not-met registry settings and Apply recommended to set the recommended value; "+
            "Pathweft saves each original value, so Restore puts it back. Services, scheduled tasks, Microsoft Defender and BitLocker findings are not changed here. "+
            $"{skipped:N0} list checks need audit or security policy export, user rights, firewall rules, process mitigations or boot configuration tools that Pathweft does not run, so they are not listed.";
    }
    async Task AnalyzeAll()
    {
        var rows=Maintenance.Read("Cleanup",reading.Token);
        // MAINT-93: the batch keeps its "i of N" step on the status bar while each row is analysed
        analyzingAll=true;try{
        for(int i=0;i<rows.Length;i++)
        {
            reading.Token.ThrowIfCancellationRequested();
            status.Text=$"Analyzing {i+1} of {rows.Length} · {rows[i].Name}…";
#if DEBUG
            if(AnalyzeStepForVerification!=null)await AnalyzeStepForVerification(i);
#endif
            reading.Token.ThrowIfCancellationRequested();
            try{await AnalyzeRow(rows[i],false);}
            catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {PublishReview(rows[i] with{State="Unavailable",Details="Could not review this category.\n"+error.Message,Bytes=null,CanChange=false});}
        }
        }finally{analyzingAll=false;}
        status.Text="All categories reviewed. Nothing has been removed.";
    }
    async Task AnalyzeRow(MaintenanceRow row,bool allowElevation)
    {
        analyzedRows.Remove(row.Id);
        if(reviews.Remove(row.Id,out var previous))previous.Dispose();
        if(elevatedReviews.Remove(row.Id,out var old))await old.DisposeAsync();
        var target=CleanupReview.Targets.Single(t=>t.Id==row.Id);if(!analyzingAll)status.Text="Analyzing "+row.Name+"…";
        PublishReview(row with{State="Analyzing…",CanChange=false});
        MaintenanceRow result;
        if(allowElevation&&CleanupReview.Protected(row.Id))
        {
            var client=new MaintenanceClient();
            try
            {
                var reply=await client.Start(new("analyze",row.Id,Maintenance.Journal,Path.Combine(DataFolder.Cache,"Maintenance")),true,reading.Token);
                if(!reply.Ok)throw new InvalidOperationException(reply.Message);
                elevatedReviews.Add(row.Id,client);result=reply.Row;
            }
            catch{await client.DisposeAsync();PublishReview(row with{State="Administrator review unavailable",CanChange=false});throw;}
        }
        else
        {
            var review=new CleanupReview(target);
            try{await Task.Run(()=>review.Analyze(reading.Token));reviews.Add(row.Id,review);result=review.Row;}
            catch(OperationCanceledException){review.Dispose();PublishReview(row with{State="Cancelled",CanChange=false});throw;}
            catch{review.Dispose();throw;}
        }
        PublishReview(result);
    }
    void PublishReview(MaintenanceRow result)
    {
        analyzedRows[result.Id]=result;
        if(Category=="Cleanup"&&table.ItemsSource is IEnumerable<MaintenanceRow> shown)SetRows(shown.Select(r=>r.Id==result.Id?result:r).ToArray());
        Summary("Cleanup",Maintenance.Read("Cleanup",reading.Token).Select(r=>analyzedRows.GetValueOrDefault(r.Id,r)));
    }
    void Presentation()
    {
        bool narrow=ActualWidth<600;title.Text=narrow?Category:"Maintenance · "+Category;title.ToolTip="Maintenance · "+Category;
        description.ToolTip=fullDescription;
        description.Text=!narrow?fullDescription:Category switch
        {
            "Cleanup"=>"Automatic estimates. Select temporary files or obsolete package versions to clean.",
            "Startup"=>"Windows startup entries by source. Disable saves their original state for Restore.",
            "Services"=>"Stop and disable a reviewed service; Restore returns its startup settings.",
            "Windows tweaks"=>"Review each setting before applying. Restore returns saved values.",
            _=>packages.ActiveTab switch
            {
                WindowsAppsTab.Discover=>"Search and install packages across detected managers.",
                WindowsAppsTab.Updates=>"Available package updates. Forked and ignored packages are excluded.",
                _=>"Discover, update and uninstall installed apps and packages."
            }
        };
    }
    Task Change()=>Category switch{"Cleanup"=>Clean(),"Windows apps"=>UninstallChosen(),"Security check"=>ApplySecurity("apply"),"Startup" when table.SelectedItems.Count>1=>CleanLeftovers(),_=>Apply("apply")};
    MaintenanceRow[] Leftovers()=>table.SelectedItems.Cast<MaintenanceRow>().Where(Dead).ToArray();
    // MAINT-97/99: leftover records and entries whose program is gone; neither starts anything.
    static bool Dead(MaintenanceRow r)=>r.CanChange&&(r.Type==MaintenanceStartup.LeftoverType||r.State==MaintenanceStartup.MissingState);
    /// MAINT-98: a file opens selected in Pathweft; a registry entry opens in Registry Editor at its key, started by the
    /// administrator session so it asks no second permission; a task opens Task Scheduler and a packaged task Startup apps.
    internal event Action<string> OpenInFiles;
    async Task OpenLocation()
    {
        if(table.SelectedItem is not MaintenanceRow{Location.Length:>0} row)return;
        try
        {
            switch(row.LocationKind)
            {
                case "file":
                    if(!File.Exists(row.Location)&&!Directory.Exists(row.Location)){status.Text="The file is no longer there: "+row.Location;return;}
                    Collapse();Back?.Invoke();OpenInFiles?.Invoke(row.Location);return;
                case "registry":
                    status.Text="Opening Registry Editor at "+row.Location+"…";
                    await using(var client=new MaintenanceClient())
                    {
                        var reply=await client.Start(new("open-regedit",row.Location,null,null),true,CancellationToken.None);
                        status.Text=reply.Ok?"Registry Editor shows "+row.Location+".":"Registry Editor did not open: "+reply.Message;
                    }
                    return;
                case "task":Shell("taskschd.msc");status.Text="Task Scheduler opened; the task is "+row.Location+".";return;
                case "packaged":Shell("ms-settings:startupapps");return;
            }
        }
        catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or OperationCanceledException){status.Text="The location did not open: "+error.Message;}
        static void Shell(string target)=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target){UseShellExecute=true});
    }
    MaintenanceRow[] AllLeftovers()=>loadedRows.GetValueOrDefault("Startup")?.Where(Dead).ToArray()??[];
    MaintenanceRow[] CleanedLeftovers()=>loadedRows.GetValueOrDefault("Startup")?.Where(r=>r.Type==MaintenanceStartup.LeftoverType&&r.State=="Cleaned").ToArray()??[];
    /// MAINT-97: Restore cleaned puts back every leftover record Pathweft removed, through the same journal as Restore.
    async Task RestoreLeftovers()
    {
        var chosen=CleanedLeftovers();if(chosen.Length==0)return;int done=0;var failures=new List<string>();bool refused=false;
        foreach(var row in chosen.OrderBy(r=>r.Scope=="All users"))
        {
            bool elevated=row.Scope=="All users";
            if(reading.IsCancellationRequested||refused&&elevated){failures.Add(row.Name+": not started");continue;}
            status.Text=$"Restoring {done+failures.Count+1} of {chosen.Length} · {row.Name}…";
            MaintenanceReply reply;
            await using(var client=new MaintenanceClient())
            {
                try{reply=await client.Start(new("restore",row.Id,Maintenance.Journal,null),elevated,reading.Token);}
                catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException){reply=new(false,error.Message);}
                if(!reply.Ok&&elevated&&!client.Connected)refused=true;
            }
            if(reply.Ok)done++;else failures.Add(row.Name+": "+reply.Message);
        }
        if(reading.IsCancellationRequested){reading.Dispose();reading=new();}
        await Load();
        statusBar.Show(MaintenanceStatusBar.LeftoversRestored(done,chosen.Length,failures));
    }
    /// Several leftover startup records at once, each through its own worker and journaled like a single Clean, so
    /// Restore returns any of them. All-users records use the administrator session, which asks once.
    async Task CleanLeftovers()=>await CleanLeftovers(null);
    async Task CleanLeftovers(MaintenanceRow[] all)
    {
        var chosen=all??Leftovers();if(all==null&&chosen.Length!=table.SelectedItems.Count||chosen.Length==0)return;int cleaned=0;var failures=new List<string>();bool refused=false;
        foreach(var row in chosen.OrderBy(r=>r.Scope=="All users"||r.Id.StartsWith("service:")))
        {
            bool elevated=row.Scope=="All users"||row.Id.StartsWith("service:");
            if(reading.IsCancellationRequested||refused&&elevated){failures.Add(row.Name+": not started");continue;}
            status.Text=$"Cleaning {cleaned+failures.Count+1} of {chosen.Length} · {row.Name}…";
            MaintenanceReply reply;
            await using(var client=new MaintenanceClient())
            {
                try{reply=await client.Start(new("apply",row.Id,Maintenance.Journal,null),elevated,reading.Token);}
                catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException){reply=new(false,error.Message);}
                // administrator permission cancelled: the other all-users records are not started
                if(!reply.Ok&&elevated&&!client.Connected)refused=true;
            }
            if(reply.Ok)cleaned++;else failures.Add(row.Name+": "+reply.Message);
        }
        if(reading.IsCancellationRequested){reading.Dispose();reading=new();}
        await Load();
        statusBar.Show(MaintenanceStatusBar.Leftovers(cleaned,chosen.Length,failures));
    }
    /// MAINT-90: the selected Security check rows, each through its own worker and journaled like a Windows tweak, so
    /// Restore returns any of them. Machine settings use the administrator session, which asks once.
    async Task ApplySecurity(string action)
    {
        bool apply=action=="apply";Dictionary<string,MaintenanceUndo> saved;
        try{saved=Maintenance.Undo();}catch(Exception error)when(error is IOException or JsonException or UnauthorizedAccessException){status.Text="Saved maintenance state unavailable: "+error.Message;return;}
        var chosen=table.SelectedItems.Cast<MaintenanceRow>().Where(r=>apply?r.CanChange:saved.ContainsKey(r.Id)).ToArray();if(chosen.Length==0)return;
        string names=string.Join("\n",chosen.Take(8).Select(r=>"• "+r.Name))+(chosen.Length>8?$"\n… and {chosen.Length-8} more":"");
        if(PromptDialog.Choose(Window.GetWindow(this),
                apply?$"Apply the recommended value for {chosen.Length:N0} setting{(chosen.Length==1?"":"s")}?":$"Restore the original value for {chosen.Length:N0} setting{(chosen.Length==1?"":"s")}?",
                apply?$"{names}\n\nSome hardening turns off features older programs or devices still use. Pathweft saves each original value; Restore puts it back.":names,
                "Cancel",apply?"Apply":"Restore")!=1)return;
        int done=0;var failures=new List<string>();bool refused=false;
        foreach(var row in chosen)
        {
            bool elevated;try{elevated=Maintenance.TweakEdits(row.Id).Any(e=>e.Hive=="HKEY_LOCAL_MACHINE");}catch(Exception error)when(error is ArgumentException or InvalidOperationException or IOException){failures.Add(row.Name+": "+error.Message);continue;}
            if(reading.IsCancellationRequested||refused&&elevated){failures.Add(row.Name+": not started");continue;}
            status.Text=$"{(apply?"Applying":"Restoring")} {done+failures.Count+1} of {chosen.Length} · {row.Name}…";
            MaintenanceReply reply;
            await using(var client=new MaintenanceClient())
            {
                try{reply=await client.Start(new(action,row.Id,Maintenance.Journal,null),elevated,reading.Token);}
                catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException){reply=new(false,error.Message);}
                // administrator permission cancelled: the remaining machine settings are not started
                if(!reply.Ok&&elevated&&!client.Connected)refused=true;
            }
            if(reply.Ok)done++;else failures.Add(row.Name+": "+reply.Message);
        }
        if(reading.IsCancellationRequested){reading.Dispose();reading=new();}
        await Load();
        statusBar.Show(MaintenanceStatusBar.Security(apply,done,chosen.Length,failures));
    }
    // Desktop programs and Chocolatey run from the approved administrator session (no further UAC); Store and Scoop
    // stay with the current user. Without an approved session the uninstaller may ask Windows for elevation itself.
    async Task<MaintenanceApps.Outcome> Uninstall(InstalledApp app,bool quiet)
    {
        if(app.Source is MaintenanceApps.Store or MaintenanceApps.Scoop||!AdministratorSession.Available)return await MaintenanceApps.Uninstall(app.Id,quiet,reading.Token);
        await using var client=new MaintenanceClient();MaintenanceReply reply;
        try{reply=await client.Start(new("uninstall-app",app.Id,Maintenance.Journal,quiet?"quiet":""),true,reading.Token);}
        catch(OperationCanceledException){return new("Not waited","Pathweft stopped waiting; the uninstaller may still be open.");}
        if(!reply.Ok)throw new IOException(reply.Message);
        return JsonSerializer.Deserialize<MaintenanceApps.Outcome>(reply.Message)??throw new InvalidDataException("Invalid uninstall result");
    }
    internal void TriggerS47bUninstall(MaintenanceRow[] rows)
    {
        table.SelectedItems.Clear();
        foreach(var r in rows)table.SelectedItems.Add(r);
        Queue(UninstallApps);
    }
    // MAINT-79: toggled (or highlighted) Installed rows; Windows apps entries use their uninstallers, package-manager-only apps their manager.
    internal (MaintenanceRow[] Apps,MaintenanceRow[] Packages) SplitUninstall(MaintenanceRow[] rows)
    {
        var valid=rows.Where(r=>r!=null&&r.CanChange).ToArray();
        return (valid.Where(r=>apps.ContainsKey(r.Id)).ToArray(),valid.Where(r=>!apps.ContainsKey(r.Id)&&r.Entry!=null).ToArray());
    }
    Task UninstallChosen()
    {
        var (appRows,packageRows)=SplitUninstall(packages.ChosenInstalledRows());
        if(packageRows.Length>0)packages.UninstallPackages(packageRows);
        return appRows.Length>0?UninstallApps(appRows):Task.CompletedTask;
    }
    internal void RefreshActions()=>UpdateActions();
    internal bool UninstallEnabledForVerification=>change.IsEnabled;
    // MAINT-34/35: confirmation names every app; one uninstaller at a time in BCU order; Cancel stops between apps.
    Task UninstallApps()=>UninstallApps(table.SelectedItems.Cast<MaintenanceRow>().ToArray());
    async Task UninstallApps(MaintenanceRow[] rows)
    {
        var chosen=rows.Where(r=>r.CanChange&&apps.ContainsKey(r.Id)).Select(r=>apps[r.Id]).ToArray();if(chosen.Length==0)return;
        var answer=UninstallConfirmWindow.Ask(Window.GetWindow(this),MaintenanceApps.Order(chosen,true));if(!answer.Accept)return;
        var ordered=MaintenanceApps.Order(chosen,answer.Quiet);
        bool verifying=false;
#if DEBUG
        verifying=UninstallConfirmWindow.AnswerForVerification!=null;
#endif
        if(answer.RestorePoint)
        {
            status.Text="Creating a Windows restore point…";MaintenanceReply point;
            await using(var client=new MaintenanceClient())point=await client.Start(new("restore-point","",Maintenance.Journal,null),true,reading.Token);
            bool proceed=point.Ok;
#if DEBUG
            if(!proceed&&ContinueWithoutRestorePointForVerification!=null)proceed=ContinueWithoutRestorePointForVerification(point.Message);else
#endif
            if(!proceed)proceed=PromptDialog.Choose(Window.GetWindow(this),"The restore point was not created",point.Message+"\n\nUninstall anyway?","Cancel","Uninstall anyway")==1;
            if(!proceed){status.Text="Uninstall not started. "+point.Message;return;}
        }
        var results=new List<(InstalledApp App,MaintenanceApps.Outcome Outcome)>();int removed=0,failed=0;
        foreach(var app in ordered)
        {
            if(reading.IsCancellationRequested){results.Add((app,new("Not started","Cancelled before it started.")));continue;}
            status.Text=$"Uninstalling {results.Count+1} of {ordered.Length} · {app.Name}…";
            MaintenanceApps.Outcome outcome;
            try{outcome=await Uninstall(app,answer.Quiet);}
            catch(Exception error)when(error is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
            {outcome=new("Failed",error.Message);}
            if(outcome.State=="Removed"){removed++;removedApps[app.Id]=(app,"Removed");}else if(outcome.State=="Failed")failed++;
            results.Add((app,outcome));status.Text=Said(results[^1]);
        }
        if(reading.IsCancellationRequested){reading.Dispose();reading=new();}
        await Load();
        if(ordered.Length==1)status.Text=Said(results[0]);else statusBar.Show(MaintenanceStatusBar.Uninstalled(removed,failed,ordered.Length));
#if DEBUG
        UninstallResultsForVerification=results.Select(Said).ToArray();
        if(UninstallResultsWindow.ShownForVerification!=null)verifying=false;
#endif
        // MAINT-94: several apps end in a results window with a pill per outcome, not a message box of text lines.
        if(ordered.Length>1&&!verifying)UninstallResultsWindow.Show(Window.GetWindow(this),results);
        static string Said((InstalledApp App,MaintenanceApps.Outcome Outcome) r)=>r.App.Name+": "+r.Outcome.State+(r.Outcome.Message.Length>0?" — "+r.Outcome.Message:"");
    }
    async Task FindLeftovers()
    {
        if(table.SelectedItem is not MaintenanceRow row||!removedApps.TryGetValue(row.Id,out var entry))return;
        status.Text="Looking for what "+entry.App.Name+" left behind…";
        var found=await Task.Run(()=>MaintenanceLeftovers.Scan(entry.App,reading.Token),reading.Token);
        string result=await LeftoversWindow.Show(Window.GetWindow(this),entry.App,found);
        if(result!=null)removedApps[row.Id]=(entry.App,"Removed · leftovers cleaned");
        await Load();status.Text=result??(found.Length==0?"No leftovers found for "+entry.App.Name+".":"Leftovers kept.");
    }
    async Task ReviewProtected()
    {
        if(Category!="Cleanup"||table.SelectedItem is not MaintenanceRow row||!CleanupReview.Protected(row.Id))return;
        await AnalyzeRow(row,true);
        status.Text="Administrator review ready. Select Clean reviewed to remove unchanged files.";
    }
    async Task Clean()
    {
        if(table.SelectedItem is not MaintenanceRow row)return;
        // MAINT-96: update files are not removed while this page's Windows Update operation may still use them.
        if(row.Id=="wu-downloads"&&updateView.Busy){status.Text="Windows Update is busy on its page. Clean its downloads after it finishes.";return;}
        cleaning=true;UpdateActions();string category=Category;status.Text="Preparing cleanup…";
        var progress=new CleanupProgressWindow(Window.GetWindow(this),row.Name,()=>reading.Cancel());
        progress.Show();bool completed=false;
        try
        {
        analyzedRows.Remove(row.Id);
        if(elevatedReviews.Remove(row.Id,out var client))
        {
            try{var reply=await client.Send(new("clean",row.Id,null,null),reading.Token,progress.Report);status.Text=reply.Message;bool cancelled=reply.Outcome?.Cancelled==true;progress.Finish(reply.Message,!reply.Ok||reply.Outcome is{Skipped:>0}||cancelled,reply.Outcome?.Details,cancelled);completed=true;}finally{await client.DisposeAsync();}
        }
        else if(reviews.Remove(row.Id,out var review))
        {
            try
            {
                var result=await Task.Run(()=>review.Clean(reading.Token,progress.Report));
                string size=review.Row.Bytes.HasValue?$" · {MainWindow.Fmt(result.Bytes)}":"";
                status.Text=$"{result.Deleted:N0} removed{size} · {result.Skipped:N0} skipped"+(result.Cancelled?" · cancelled":"");
                progress.Finish(status.Text,result.Skipped>0||result.Cancelled||result.Failed,result.Details,result.Cancelled,result.Failed);completed=true;
            }
            finally{review.Dispose();}
        }
        var original=CleanupReview.Targets.Single(t=>t.Id==row.Id);var reset=new MaintenanceRow(row.Id,row.Name,row.Scope,"Updating…",original.Description);
        var rows=loadedRows[category].Select(r=>analyzedRows.GetValueOrDefault(r.Id,r)).Select(r=>r.Id==row.Id?reset:r).ToArray();
        loadedRows[category]=rows;if(Category==category)SetRows(rows);Summary(category,rows);
        string outcome=status.Text;
        try{await AnalyzeRow(reset,false);status.Text=outcome;}
        catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {PublishReview(reset with{State="Unavailable",Details="Could not review this category.\n"+error.Message,Bytes=null,CanChange=false});status.Text=outcome;}
        }
        catch(Exception error){refreshPending=true;if(completed)throw;bool cancelled=error is OperationCanceledException;progress.Finish(cancelled?"Cleanup cancelled.":error.Message,true,"",cancelled,failed:!cancelled);completed=true;throw;}
        finally{cleaning=false;if(!completed)progress.Finish("Cleanup ended.",false);}
    }
    async Task Apply(string action)
    {
        var row=table.SelectedItem as MaintenanceRow;if(row==null&&action!="restore-point")return;
        string id=row?.Id??"";bool elevated=action=="restore-point"||id.StartsWith("service:")||row?.Scope=="All users";
        if(id.StartsWith("tweak:"))elevated=Maintenance.TweakEdits(id).Any(e=>e.Hive=="HKEY_LOCAL_MACHINE")||Maintenance.Tweak(id).TaskPaths.Length>0||Maintenance.Tweak(id).Components.Length>0;
        // Risky rules need an explicit choice; No is the default (MAINT-26).
        if(action=="apply"&&row.Risk is "Caution" or "High"&&PromptDialog.Choose(Window.GetWindow(this),
            $"Apply \"{row.Name}\"?",$"{MaintenanceGuidance.RiskText(row.Risk)}\n\nRestore returns the exact saved original settings.","Cancel","Apply")!=1)return;
        await using var client=new MaintenanceClient();status.Text="Waiting for Windows…";
        var result=await client.Start(new(action,id,Maintenance.Journal,null),elevated,reading.Token);string message=result.Message;
        await Load();status.Text=message;
    }
    Task Export()
    {
        if(table.SelectedItem is not MaintenanceRow row)return Task.CompletedTask;
        var dialog=new SaveFileDialog{Filter="Maintenance selection|*.json",FileName="Pathweft-maintenance.json"};if(dialog.ShowDialog(Window.GetWindow(this))!=true)return Task.CompletedTask;
        WriteSelection(dialog.FileName,row.Id);status.Text="Selection exported. Original settings remain in this computer's maintenance journal.";return Task.CompletedTask;
    }
    Task Import()
    {
        var dialog=new OpenFileDialog{Filter="Maintenance selection|*.json"};if(dialog.ShowDialog(Window.GetWindow(this))!=true)return Task.CompletedTask;
        SelectImported(dialog.FileName);return Task.CompletedTask;
    }
    internal static void WriteSelection(string file,string id)
    {
        Maintenance.TweakEdits(id);
        File.WriteAllText(file,JsonSerializer.Serialize(new{format="pathweft-maintenance-1",tweaks=new[]{id}},new JsonSerializerOptions{WriteIndented=true}));
    }
    void SelectImported(string file)
    {
        if(new FileInfo(file).Length>32768)throw new InvalidDataException("Maintenance selection is too large");
        using var json=JsonDocument.Parse(File.ReadAllText(file));var root=json.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("format",out var format)||format.ValueKind!=JsonValueKind.String||format.GetString()!="pathweft-maintenance-1"||
           !root.TryGetProperty("tweaks",out var tweaks)||tweaks.ValueKind!=JsonValueKind.Array||tweaks.GetArrayLength()!=1||tweaks[0].ValueKind!=JsonValueKind.String)
            throw new InvalidDataException("Import a Pathweft maintenance selection containing one Windows tweak");
        string id=tweaks[0].GetString();Maintenance.TweakEdits(id);
        var row=((IEnumerable<MaintenanceRow>)table.ItemsSource).SingleOrDefault(r=>r.Id==id)??throw new InvalidDataException("Selection names an unsupported Windows tweak");
        table.SelectedItem=row;status.Text="Selection imported. Review and Apply to change Windows.";
    }
    void UpdateActions()
    {
        if(change==null)return;bool cleanup=Category=="Cleanup",tweaks=Category=="Windows tweaks";var row=table.SelectedItem as MaintenanceRow;
        bool idle=!busy;
        bool inspectable=idle||inspecting||cleaning;filters.IsEnabled=inspectable;
        foreach(var button in new[]{change,protectedReview,restore,resetDefault,restorePoint,export,import,findLeftovers})button.IsEnabled=idle;
        for(int i=0;i<Categories.Length;i++)if(cardButtons[i]!=null){cardButtons[i].IsEnabled=Categories[i]=="Windows Update"?!disposed:idle||inspectable&&loadedRows.ContainsKey(Categories[i]);cardButtons[i].Tag=Expanded&&i==selectedCategory?"on":null;AutomationProperties.SetItemStatus(cardButtons[i],Expanded&&i==selectedCategory?"Selected":"");}
        table.IsEnabled=inspectable;
        bool appsCategory=Category=="Windows apps";
        bool appsInstalledTab=appsCategory&&packages.ActiveTab==WindowsAppsTab.Installed;
        var chosen=appsInstalledTab?packages.ChosenInstalledRows():[];
        var leftovers=Category=="Startup"?Leftovers():[];
        change.Content=Category switch{"Cleanup"=>"Clean reviewed","Startup" when table.SelectedItems.Count>1=>$"Clean {leftovers.Length} leftovers","Startup" when row?.Type==MaintenanceStartup.LeftoverType=>"Clean","Startup"=>"Disable","Services"=>"Stop and disable","Windows apps"=>chosen.Length>1?"Uninstall selected…":"Uninstall…",
            "Security check"=>table.SelectedItems.Count>1?$"Apply {table.SelectedItems.Count:N0} recommended":"Apply recommended",_=>"Apply"};
        bool protectedCategory=cleanup&&row!=null&&CleanupReview.Protected(row.Id);
        bool reviewed=row!=null&&(protectedCategory?elevatedReviews.ContainsKey(row.Id):reviews.ContainsKey(row.Id)||elevatedReviews.ContainsKey(row.Id));
        change.IsEnabled=appsInstalledTab?idle&&chosen.Length>0&&chosen.All(r=>r.CanChange):Category=="Startup"&&table.SelectedItems.Count>1?idle&&leftovers.Length==table.SelectedItems.Count:idle&&row?.CanChange==true&&(!cleanup||reviewed);
        bool security=Category=="Security check";var selectedRows=table.SelectedItems.Cast<MaintenanceRow>().ToArray();
        if(security)change.IsEnabled=idle&&selectedRows.Length>0&&selectedRows.All(r=>r.CanChange);
        change.ToolTip=security?"Set the recommended registry value. Pathweft saves the original value for Restore.":null;
        change.Visibility=appsCategory&&!appsInstalledTab?Visibility.Collapsed:Visibility.Visible;
        openTweak.Visibility=security&&row!=null&&securityTweaks.ContainsKey(row.Id)?Visibility.Visible:Visibility.Collapsed;openTweak.IsEnabled=idle;
        findLeftovers.Visibility=appsInstalledTab?Visibility.Visible:Visibility.Collapsed;
        openLocation.Visibility=Category=="Startup"&&row?.LocationKind is {Length:>0}?Visibility.Visible:Visibility.Collapsed;openLocation.IsEnabled=!disposed&&table.SelectedItems.Count<=1;
        int allLeftovers=Category=="Startup"?AllLeftovers().Length:0,cleanedLeftovers=Category=="Startup"?CleanedLeftovers().Length:0;
        cleanAll.Visibility=allLeftovers>0?Visibility.Visible:Visibility.Collapsed;cleanAll.IsEnabled=idle;
        cleanAll.Content=AllLeftovers().Any(r=>r.State==MaintenanceStartup.MissingState)?$"Clean all {allLeftovers:N0} dead entries":$"Clean all {allLeftovers:N0} leftovers";
        restoreCleaned.Visibility=cleanedLeftovers>0?Visibility.Visible:Visibility.Collapsed;restoreCleaned.Content=$"Restore {cleanedLeftovers:N0} cleaned";restoreCleaned.IsEnabled=idle;
        findLeftovers.IsEnabled=idle&&chosen.Length==1&&removedApps.ContainsKey(chosen[0].Id);
        protectedReview.Visibility=protectedCategory&&!elevatedReviews.ContainsKey(row.Id)?Visibility.Visible:Visibility.Collapsed;
        protectedReview.IsEnabled=idle&&protectedCategory;
        restore.Visibility=Category is "Startup" or "Services" or "Windows tweaks" or "Security check"?Visibility.Visible:Visibility.Collapsed;
        try{var undo=Maintenance.Undo();restore.IsEnabled=restore.Visibility==Visibility.Visible&&idle&&(security?selectedRows.Any(r=>undo.ContainsKey(r.Id)):row!=null&&undo.ContainsKey(row.Id));}catch(Exception error)when(error is IOException or JsonException or UnauthorizedAccessException){restore.IsEnabled=false;status.Text="Saved maintenance state unavailable: "+error.Message;}
        resetDefault.Visibility=tweaks&&row?.State==Maintenance.OutsideState?Visibility.Visible:Visibility.Collapsed;
        restorePoint.Visibility=export.Visibility=import.Visibility=tweaks?Visibility.Visible:Visibility.Collapsed;
        export.IsEnabled=idle&&row!=null;cancel.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
    }
    // #48: the Windows Update page replaces the table area; it is not part of the panel's busy queue, so it opens while other categories load.
    void OpenUpdates(int index)
    {
        if(disposed)return;
        StopDetails();
        if(Expanded&&Category!="Windows Update")filterStates[Category]=(search.Text,groups.SelectedItem as string);
        bool switched=!Expanded||selectedCategory!=index;
        selectedCategory=index;Expanded=true;Visibility=Visibility.Visible;AnalysisChanged?.Invoke();
        if(switched)Motion.Swap(this);
        ShowPage(true);fullDescription="";Presentation();UpdateActions();
        updateView.EnsureSearched();
    }
    void ShowPage(bool updates)
    {
        pageScroll.Visibility=updates?Visibility.Collapsed:Visibility.Visible;updateView.Visibility=updates?Visibility.Visible:Visibility.Collapsed;
        if(!updates)packages.SetVisible(Category=="Windows apps");
        if(!updates&&Category=="Startup"&&!disposed)_ = bootTimes.Show(reading.Token);else bootTimes.Hide();
    }
    // The card: available updates, with a bar of the groups.
    void UpdateCard()
    {
        if(disposed)return;int index=Array.IndexOf(Categories,"Windows Update");
        var groups=updateView.GroupCounts;
        if(updateView.SearchError!=null&&!updateView.Searched){cardValues[index].Text="—";cardSubtitles[index].Text="Search failed";SetParts(index,[]);cardLegends[index].Text="";}
        else if(!updateView.Searched){cardValues[index].Text="—";cardSubtitles[index].Text=updateView.Busy?"Searching…":"Open to check";}
        else
        {
            cardValues[index].Text=updateView.AvailableCount.ToString("N0");cardSubtitles[index].Text=updateView.AvailableCount==1?"available update":"available updates";
            SetParts(index,groups.Select((g,i)=>new CardPart(g.Group,g.Count,g.Group switch{"Optional and preview"=>"Optional","Definitions"=>"Defs",_=>g.Group},g.Count.ToString("N0"),"Accent",AppShades[Math.Min(i,AppShades.Length-1)])).ToArray());
            if(groups.Length==0)cardLegends[index].Text="Up to date";
        }
        cardButtons[index].ToolTip="Windows Update · "+cardValues[index].Text+" · "+cardSubtitles[index].Text+(groups.Length>0?"\n"+string.Join("\n",groups.Select(g=>g.Group+": "+g.Count.ToString("N0"))):"");
    }
    internal Task Hide()=>hiding??=Retire();
    async Task Retire()
    {
        Collapse();Motion.SetShown(cards,false);reading.Cancel();updateView.StopSearch();await work;
        foreach(var review in reviews.Values)review.Dispose();reviews.Clear();
        foreach(var client in elevatedReviews.Values)await client.DisposeAsync();elevatedReviews.Clear();
        analyzedRows.Clear();loadedRows.Clear();filterStates.Clear();visitedCategories.Clear();overviewFresh.Clear();refreshPending=appsPending=false;
    }
    internal void GoBack(){Collapse();Back?.Invoke();}
    internal void Collapse()
    {
        StopDetails();Expanded=false;Visibility=Visibility.Collapsed;UpdateActions();AnalysisChanged?.Invoke();
    }
    async Task Overview()
    {
        var rows=await Task.Run(()=>new[]{"Cleanup","Startup","Services","Windows tweaks"}.Select(category=>(category,rows:Maintenance.Read(category,reading.Token))).ToArray(),reading.Token);
        foreach(var item in rows){loadedRows[item.category]=item.rows;Summary(item.category,item.category=="Cleanup"?item.rows.Select(r=>analyzedRows.GetValueOrDefault(r.Id,r)):item.rows);}
        UpdateActions();
        // Owner on 1.1.165: the Cleanup card "takes a long wile to load" and Windows apps "is not clickable": the Cleanup
        // sizes now come in while the apps and the security check are read, and each card is enabled as its rows arrive.
        var sizing=AnalyzeAll();
        overviewReads=ReadRest();
        await Task.WhenAll(sizing,overviewReads);
        async Task ReadRest()
        {
            var appRows=await ReadApps();loadedRows["Windows apps"]=appRows;Summary("Windows apps",appRows);UpdateActions();
            if(!packages.IsLoaded&&packages.StartPrefetch(reading.Token)){SetParts(AppsCard,[]);appsBreakdown.Text="Reading package managers…";_=CountApps(apps.Values.ToArray());}
            var securityRows=await ReadSecurity();loadedRows["Security check"]=securityRows;Summary("Security check",securityRows);UpdateActions();
            overviewFresh.Clear();overviewFresh.UnionWith(loadedRows.Keys);
        }
    }
    // MAINT-85: the card counts what the Installed view lists, per package manager, once the managers' lists are read.
    async Task CountApps(InstalledApp[] found)
    {
        try{var installed=await packages.PrefetchedInstalledAsync(found);if(installed!=null&&!packages.IsLoaded)ShowAppCounts(installed);}
        catch(OperationCanceledException){}
        catch(Exception error){if(!disposed&&!packages.IsLoaded){SetParts(AppsCard,[]);appsBreakdown.Text="Package managers not read: "+error.Message;}}
    }
    void ShowAppCounts(PackageEntry[] installed)
    {
        if(disposed||installed==null)return;
        var counts=PackageEngine.CountBySource(installed);int index=Array.IndexOf(Categories,"Windows apps");
        SetParts(index,counts.Select((c,i)=>new CardPart(c.Label,c.Count,ShortSource(c.Label),c.Count.ToString("N0"),"Accent",AppShades[Math.Min(i,AppShades.Length-1)])).ToArray());
        if(counts.Length==0)appsBreakdown.Text="No apps found";
        cardSubtitles[index].Text=$"optional of {installed.Length:N0} apps";
        cardButtons[index].ToolTip="Windows apps · "+(appsOptional.Length>0?appsOptional+" ":"")+$"optional · {installed.Length:N0} installed apps"+"\n"+string.Join("\n",counts.Select(c=>$"{c.Label}: {c.Count:N0}"));
    }
    internal string AppsBreakdownForVerification=>string.Concat(appsBreakdown.Inlines.OfType<System.Windows.Documents.Run>().Select(r=>r.Text));
    internal int AppsBarSegmentsForVerification=>appsBar.Children.Count;
    internal double AppsLegendOverflowForVerification=>appsBreakdown.DesiredSize.Width-appsBreakdown.ActualWidth;
    void SetParts(int index,CardPart[] parts)
    {
        parts=parts.Where(p=>p.Weight>0).ToArray();cardParts[index]=parts;
        var bar=cardBars[index];bar.Children.Clear();bar.ColumnDefinitions.Clear();
        for(int i=0;i<parts.Length;i++)
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(parts[i].Weight,GridUnitType.Star)});
            var segment=new Border{CornerRadius=new CornerRadius(2),Margin=new(0,0,i==parts.Length-1?0:2,0),Opacity=parts[i].Opacity,ToolTip=$"{parts[i].Label}: {parts[i].Value}"};
            segment.SetResourceReference(Border.BackgroundProperty,parts[i].Brush);Grid.SetColumn(segment,i);bar.Children.Add(segment);
        }
        bar.Visibility=parts.Length>0?Visibility.Visible:Visibility.Collapsed;
        cardLegends[index].Inlines.Clear();Legend(index);
    }
    // The legend shows the largest parts that fit the card's width, each after a swatch of its bar colour, then "+N more".
    void Legend(int index)
    {
        var parts=cardParts[index];var legend=cardLegends[index];if(parts.Length==0)return;
        double width=legend.ActualWidth;if(width<=0)width=double.MaxValue;
        var typeface=new Typeface(legend.FontFamily,legend.FontStyle,legend.FontWeight,legend.FontStretch);
        double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double Measure(string text)=>new FormattedText(text,System.Globalization.CultureInfo.CurrentUICulture,FlowDirection,typeface,legend.FontSize,Brushes.Black,dpi).WidthIncludingTrailingWhitespace;
        string Entry(int i)=>$"{parts[i].Short} {parts[i].Value}";
        int shown=parts.Length;
        // Swatch 7 plus its 4 right margin, and 8 before every swatch after the first.
        double Needed(int k)=>Enumerable.Range(0,k).Sum(i=>Measure(Entry(i))+11+(i==0?0:8))+(k<parts.Length?Measure($"  +{parts.Length-k} more"):0);
        while(shown>1&&Needed(shown)>width)shown--;
        legend.Inlines.Clear();
        for(int i=0;i<shown;i++)
        {
            var swatch=new Border{Width=7,Height=7,CornerRadius=new CornerRadius(1.5),Margin=new(i==0?0:8,0,4,0),Opacity=parts[i].Opacity};
            swatch.SetResourceReference(Border.BackgroundProperty,parts[i].Brush);
            legend.Inlines.Add(new System.Windows.Documents.InlineUIContainer(swatch){BaselineAlignment=BaselineAlignment.Center});
            legend.Inlines.Add(new System.Windows.Documents.Run(Entry(i)));
        }
        if(shown<parts.Length)legend.Inlines.Add(new System.Windows.Documents.Run($"  +{parts.Length-shown} more"));
    }
    Task overviewReads=Task.CompletedTask;
    internal Task OverviewReadsForVerification=>overviewReads;
    internal MaintenanceRow[] LoadedRowsForVerification(string category)=>loadedRows.GetValueOrDefault(category);
    internal async Task SettledForVerification(){Task observed;do{observed=work;await observed;}while(work!=observed);}
    internal bool CardEnabledForVerification(string category)=>cardButtons[Array.IndexOf(Categories,category)].IsEnabled;
    void Summary(string category,IEnumerable<MaintenanceRow> items)
    {
        int index=Array.IndexOf(Categories,category);var rows=items.ToArray();string value,sub,full;CardPart[] parts=null;
        CardPart Part(string label,int count,string brush,double opacity=1)=>new(label,count,label,count.ToString("N0"),brush,opacity);
        if(category=="Cleanup")
        {
            var sized=rows.Where(x=>x.Bytes.HasValue).ToArray();
            int reviewed=rows.Count(x=>x.State is not ("Not analyzed" or "Analyzing…"));
            value=sized.Length>0?MainWindow.Fmt(sized.Sum(x=>x.Bytes.Value)):"—";
            sub=reviewed==0?"Review pending":reviewed<rows.Length?$"{reviewed} of {rows.Length} reviewed":"can be freed";
            full=reviewed>0?$"up to · {sized.Length} sized · {reviewed} of {rows.Length} reviewed":"Review pending";
            parts=sized.Where(x=>x.Bytes>0).OrderByDescending(x=>x.Bytes).Select((x,i)=>new CardPart(x.Name,x.Bytes.Value,x.Name,x.Size,"Accent",AppShades[Math.Min(i,AppShades.Length-1)])).ToArray();
        }
        else if(category=="Startup")
        {
            int enabled=rows.Count(x=>x.State=="Enabled"),off=rows.Count(x=>x.State is "Disabled" or "Cleaned");
            value=enabled.ToString("N0");sub="enabled at startup";full="startup entries enabled";
            int missing=rows.Count(x=>x.State==MaintenanceStartup.MissingState);
            parts=[Part("Enabled",enabled,"Accent"),Part("Disabled",off,"Muted",.45),Part("Target missing",missing,"TransferError"),Part("Needs review",rows.Length-enabled-off-missing,"TransferWarn")];
        }
        else if(category=="Services")
        {
            int automatic=rows.Count(x=>x.StartupMode.StartsWith("Automatic")),manual=rows.Count(x=>x.StartupMode=="Manual"),disabled=rows.Count(x=>x.StartupMode=="Disabled");
            value=automatic.ToString("N0");sub="start automatically";full=$"automatic · {rows.Length} installed services";
            parts=[Part("Automatic",automatic,"Accent"),Part("Manual",manual,"Accent",.45),Part("Disabled",disabled,"Muted",.45),Part("Other",rows.Length-automatic-manual-disabled,"Muted",.25)];
        }
        else if(category=="Windows tweaks")
        {
            var described=rows.Select(x=>MaintenanceGuidance.Describe(category,x)).ToArray();
            int pending=described.Count(MaintenanceGuidance.PendingRecommendation),applied=described.Count(x=>x.State=="Applied"&&!MaintenanceGuidance.PendingRecommendation(x));
            value=pending.ToString("N0");sub="recommended";full="recommended actions pending";
            parts=[Part("Recommended",pending,"Accent"),Part("Applied",applied,"NetworkAllowed"),Part("Other",rows.Length-pending-applied,"Muted",.45)];
        }
        else if(category=="Security check")
        {
            int notMet=rows.Count(x=>x.State==MaintenanceSecurity.NotMet),high=rows.Count(x=>x.Group=="High · not met"),met=rows.Count(x=>x.State==MaintenanceSecurity.Met);
            value=notMet.ToString("N0");sub="not met";full=$"not met · {high:N0} high";
            parts=[Part("High",high,"RiskHigh"),Part("Medium/low",notMet-high,"RiskCaution"),Part("Met",met,"NetworkAllowed"),Part("Not read",rows.Length-notMet-met,"Muted",.45)];
        }
        else
        {
            int installed=rows.Count(x=>x.State=="Installed");
            value=appsOptional=rows.Select(x=>MaintenanceGuidance.Describe(category,x)).Count(x=>x.Recommendation=="Optional"&&x.CanChange).ToString("N0");
            sub=$"optional of {installed:N0} apps";full=$"optional · {installed:N0} installed apps";
        }
        cardValues[index].Text=value;cardSubtitles[index].Text=sub;
        if(parts!=null)SetParts(index,parts);
        cardButtons[index].ToolTip=category+" · "+value+" · "+full+(parts is {Length:>0}?"\n"+string.Join("\n",cardParts[index].Select(p=>p.Label+": "+p.Value)):"");
        if(category=="Windows apps"&&packages.IsLoaded)ShowAppCounts(packages.InstalledEntries);
    }
    internal Task Show(){hiding=null;Collapse();visitedCategories.Clear();Motion.SetShown(cards,true);Queue(async()=>{await Overview();await Load();status.Text="All categories reviewed. Nothing has been removed.";},true);return work;}
    void SetRows(MaintenanceRow[] rows)
    {
        string selected=selections.GetValueOrDefault(Category);
        rows=Category is "Cleanup" or "Security check"?rows:rows.Select(r=>MaintenanceGuidance.Describe(Category,r)).ToArray();
        // MAINT-97: a cleaned leftover starts nothing and points at nothing, so it leaves the list; Restore cleaned brings it back.
        if(Category=="Startup")rows=rows.Where(r=>!(r.Type==MaintenanceStartup.LeftoverType&&r.State=="Cleaned")).ToArray();
        updatingFilters=true;string previous=filterStates.GetValueOrDefault(Category).Group;
        groups.ItemsSource=new[]{"All categories"}.Concat(rows.Select(r=>r.Group).Distinct().Order(StringComparer.CurrentCultureIgnoreCase)).ToArray();
        groups.SelectedItem=groups.Items.Cast<string>().Contains(previous)?previous:"All categories";
        string previousGoal=goals.SelectedItem as string;
        goals.ItemsSource=new[]{"All goals"}.Concat(rows.Select(r=>r.Goal).Where(g=>g.Length>0).Distinct().Order(StringComparer.CurrentCultureIgnoreCase)).ToArray();
        goals.SelectedItem=goals.Items.Cast<string>().Contains(previousGoal)?previousGoal:"All goals";
        goals.Visibility=Category=="Windows tweaks"?Visibility.Visible:Visibility.Collapsed;updatingFilters=false;
        filters.Visibility=Category is "Cleanup" or "Windows apps"?Visibility.Collapsed:Visibility.Visible;
        table.SelectionMode=Category is "Windows apps" or "Startup" or "Security check"?SelectionMode.Extended:SelectionMode.Single;
        search.Tag=Category=="Windows apps"?"Search apps and publishers":"Search settings and effects";
        table.ItemsSource=rows;SortRows();table.SelectedItem=rows.FirstOrDefault(r=>r.Id==selected&&Matches(r));Explain();
    }
    bool Matches(MaintenanceRow row)=>(groups.SelectedIndex<=0||row.Group==groups.SelectedItem as string)&&
        (Category!="Windows tweaks"||goals.SelectedIndex<=0||row.Goal==goals.SelectedItem as string)&&
        (string.IsNullOrWhiteSpace(search.Text)||string.Join(" ",row.Name,row.Type,row.State,row.Group,row.Goal,row.Risk,row.Recommendation,row.Details,row.Guidance,row.Publisher).Contains(search.Text.Trim(),StringComparison.CurrentCultureIgnoreCase));
    void FilterRows(){if(updatingFilters||table.ItemsSource==null)return;filterStates[Category]=(search.Text,groups.SelectedItem as string);CollectionViewSource.GetDefaultView(table.ItemsSource).Refresh();Explain();}
    void Explain()
    {
        StopDetails(Category=="Windows apps"&&table.SelectedItem is MaintenanceRow{Entry:not null} shown?PackageKey(shown):null);
        if(table.SelectedItem is not MaintenanceRow row){dismissedExplanation=null;explanation.Visibility=Visibility.Collapsed;return;}
        if(row.Id==dismissedExplanation){explanation.Visibility=Visibility.Collapsed;return;}
        dismissedExplanation=null;
        explanation.Visibility=Visibility.Visible;explanationTitle.Text=row.Name;
        string effect=Category switch
        {
            "Cleanup" when row.Id=="scoop-versions"=>"Clean removes each obsolete version folder and all its contents. Current versions, packages in use and external persistent data are preserved.",
            "Cleanup" when row.Id.StartsWith("manager-",StringComparison.Ordinal)=>"Clean asks this package manager to remove only the reviewed cache category. Cached downloads may be fetched again. Installed packages and manager configuration stay in place.",
            "Cleanup" when CleanupReview.Protected(row.Id)=>"Use administrator access to review protected files through Maintenance's own backend. Review does not remove anything; Clean reviewed then removes only unchanged files in that review.",
            "Cleanup"=>"Clean reviewed removes only the reviewed, unchanged files. New, changed and busy files are skipped.",
            "Startup" when row.State==MaintenanceStartup.MissingState=>"The program this entry starts is gone, so it starts nothing. Disable (or Clean all) takes it out of startup and saves it; Restore puts it back.",
            "Startup" when row.Type==MaintenanceStartup.LeftoverType=>"Clean removes this leftover record; it starts nothing and points at nothing. Clean all leftovers removes every one at once; Restore cleaned puts them back.",
            "Startup"=>"Disable prevents this entry from running at startup. Restore returns its exact saved original state. Double-click to Disable or Restore.",
            "Services"=>"Stop and disable stops this service and disables automatic startup. Restore returns its saved startup configuration without starting the service.",
            "Windows tweaks"=>"Apply changes this Windows setting. Restore returns its exact saved original values.",
            "Security check"=>(securityTweaks.TryGetValue(row.Id,out var tweak)?"Pathweft's Windows tweak “"+loadedRows.GetValueOrDefault("Windows tweaks")?.FirstOrDefault(r=>r.Id==tweak)?.Name+"” changes this setting; Open in Windows tweaks shows it. ":"")+
                (row.State==MaintenanceSecurity.NeedsAdmin?"Only administrators can read this value; it is not counted as met or not met. ":"")+securityAccess,
            _ when row.State!="Installed"=>"Removed in this session. Find leftovers looks for folders, shortcuts and registry entries it left behind.",
            _ when !row.CanChange=>"",
            _ when row.Type==MaintenanceApps.Store=>"Uninstall removes this Store app for the current user only. Reinstall it from Microsoft Store.",
            _ when row.Type==MaintenanceApps.Scoop=>"Uninstall runs Scoop's own uninstall for this app.",
            _ when row.Type==MaintenanceApps.Chocolatey=>"Uninstall runs Chocolatey's uninstall with administrator permission.",
            _=>"Uninstall runs this program's own uninstaller with the administrator access approved when Pathweft started. Pathweft cannot undo an uninstall."
        };
        string signature="";
        if(Category=="Windows apps"&&apps.TryGetValue(row.Id,out var app)&&!signatures.TryGetValue(row.Id,out signature)){signature=signatures[row.Id]="Checking the uninstaller's signature…";_=Sign(app);}
        // A protected app's guidance already says why, and a Store app's effect line says how it is removed; those detail lines would repeat them.
        string details=Category!="Windows apps"?row.Details:string.Join("\n",row.Details.Split('\n').Where(line=>!line.StartsWith("Protected · ",StringComparison.Ordinal)&&
            !(row.Type==MaintenanceApps.Store&&line.StartsWith("Uninstall: ",StringComparison.Ordinal))));
        // A package's details come from its manager once read; until then the row's own details show.
        if(Category=="Windows apps"&&row.Entry!=null&&!apps.ContainsKey(row.Id))
        {
            if(packageDetails.TryGetValue(PackageKey(row),out var loaded))details=loaded;else _=LoadPackageDetails(row);
        }
        explanationPlain=string.Join("\n",new[]{effect,Category=="Cleanup"?"":row.Guidance,details,signature??""}.Where(x=>x.Length>0));sourceText.Inlines.Clear();
        if(Category=="Security check")SecurityDetail(row,effect);else Detail(row,effect,details,signature??"");
        if(!string.IsNullOrEmpty(row.Source))
        {
            var uri=new Uri(row.Source);var link=new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("Source · "+uri.Host)){NavigateUri=uri};
            link.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"Accent");
            link.RequestNavigate+=(_,e)=>{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri){UseShellExecute=true});e.Handled=true;};
            sourceText.Inlines.Add(link);
        }
    }
    void ClearFields(){detailFields.Children.Clear();detailFields.RowDefinitions.Clear();}
    void Field(string label,FrameworkElement value)
    {
        int index=detailFields.RowDefinitions.Count;detailFields.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var caption=new TextBlock{Text=label,Margin=new(0,3,16,3),FontWeight=FontWeights.SemiBold};caption.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        Grid.SetRow(caption,index);Grid.SetRow(value,index);Grid.SetColumn(value,1);detailFields.Children.Add(caption);detailFields.Children.Add(value);
    }
    static TextBox FieldBox(string text,bool muted=false)
    {
        var box=new TextBox{Text=text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Background=Brushes.Transparent,BorderThickness=new(0),Padding=new(0),Margin=new(0,3,0,3),IsReadOnlyCaretVisible=true};
        box.SetResourceReference(Control.ForegroundProperty,muted?"Muted":"Palette.E8EEF6");return box;
    }
    // A web address opens in the browser; anything else stays selectable text.
    static FrameworkElement FieldValue(string text,bool muted)
    {
        if(!Uri.TryCreate(text.Trim(),UriKind.Absolute,out var uri)||uri.Scheme is not ("http" or "https"))return FieldBox(text,muted);
        var link=new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(text.Trim())){NavigateUri=uri,ToolTip="Open "+uri.Host};
        link.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"Accent");
        link.RequestNavigate+=(_,e)=>{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri){UseShellExecute=true});e.Handled=true;};
        var block=new TextBlock{Margin=new(0,3,0,3),TextWrapping=TextWrapping.Wrap};block.Inlines.Add(link);return block;
    }
    // Outlined: a filled chip in the warning colour leaves too little contrast for its label.
    static Border Chip(string text,string brush)
    {
        var label=new TextBlock{Text=text,FontSize=11,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
        var chip=new Border{Child=label,CornerRadius=new(9),Padding=new(8,1,8,2),Margin=new(0,0,8,4),BorderThickness=new(1),VerticalAlignment=VerticalAlignment.Center};
        chip.SetResourceReference(Border.BorderBrushProperty,brush);label.SetResourceReference(TextBlock.ForegroundProperty,brush);return chip;
    }
    internal static string StateBrush(string category,MaintenanceRow row)=>category switch
    {
        "Cleanup"=>row.Bytes>0?"Accent":row.State is "Unavailable" or "Cancelled" or "Administrator review unavailable"?"TransferWarn":"Muted",
        _ when row.State==MaintenanceStartup.MissingState=>"TransferError",
        _ when row.State is "Enabled" or "Running" or "Applied" or "Installed" or MaintenanceSecurity.Met=>"Accent",
        _ when row.State is "Needs review" or "Access denied" or "Unavailable" or MaintenanceSecurity.NotMet||row.State==Maintenance.OutsideState=>"TransferWarn",
        _=>"Muted"
    };
    internal static string SignatureBrush(string signature)=>signature.StartsWith("Uninstaller signed by",StringComparison.Ordinal)||signature.StartsWith("Signed ",StringComparison.Ordinal)||signature.StartsWith("Windows Installer",StringComparison.Ordinal)?"Accent":
        signature.StartsWith("Checking",StringComparison.Ordinal)||signature=="Package manager command"?"Muted":"TransferWarn";
    // MAINT-88: a row's details as labelled fields. Registry values, tasks and files say what they are; "Key: value" lines become their own fields.
    internal static List<(string Label,string Value)> DetailLines(string category,MaintenanceRow row,string details)
    {
        var fields=new List<(string Label,string Value)>();
        var lines=(details??"").Split('\n').Select(l=>l.TrimEnd('\r')).Where(l=>l.Trim().Length>0).ToList();
        if(lines.Count==0)return fields;
        if(category=="Cleanup")
        {
            fields.Add(("What",lines[0]));
            var notes=lines.Skip(1).Where(l=>l.Contains("could not be",StringComparison.Ordinal)).ToArray();var found=lines.Skip(1).Except(notes).ToArray();
            if(found.Length>0)fields.Add(("Found",string.Join("\n",found)));
            if(notes.Length>0)fields.Add(("Notes",string.Join("\n",notes)));
            return fields;
        }
        if(category=="Windows tweaks"){fields.Add(("Changes",details));return fields;}
        if(category=="Startup")
        {
            if(row.Missing.Length>0)fields.Add(("Missing",row.Missing));
            var parts=details.Split(" · ",3);
            if(row.Type.StartsWith("Registry",StringComparison.Ordinal)&&parts.Length==3){fields.Add(("Registry",parts[0]+(parts[1]=="Registry32"?" (32-bit view)":"")));fields.Add(("Command",parts[2]));}
            else if(row.Type=="Scheduled task"&&parts.Length==3){fields.Add(("Task",parts[0]));fields.Add(("Triggers",parts[1]));fields.Add(("Actions",parts[2]));}
            else if(row.Type is "Startup file" or "Startup shortcut")fields.Add(("File",details.Trim()));
            else fields.Add(("Details",details.Trim()));
            return fields;
        }
        // Services and Windows apps: unlabelled opening lines describe the item; "Key: value" lines are fields; later unlabelled lines are notes.
        var about=new List<string>();var notesAfter=new List<string>();bool labelled=false;
        foreach(var line in lines)
        {
            var match=System.Text.RegularExpressions.Regex.Match(line,"^([A-Z][A-Za-z ]{1,24}): (.*)$");
            if(match.Success&&!(category=="Services"&&!labelled&&about.Count==0&&match.Groups[1].Value!="Requires"))
            {
                labelled=true;string value=match.Groups[2].Value.Trim();
                if(value.Length>0&&value!="Not available")fields.Add((match.Groups[1].Value,value));
            }
            else(labelled?notesAfter:about).Add(line.Trim());
        }
        if(about.Count>0)fields.Insert(0,("About",string.Join("\n",about)));
        if(notesAfter.Count>0)fields.Add(("Notes",string.Join("\n",notesAfter)));
        return fields;
    }
    void Detail(MaintenanceRow row,string effect,string details,string signature)
    {
        ClearFields();
        var status=new WrapPanel{Margin=new(0,3,0,0)};
        status.Children.Add(Chip(row.State,StateBrush(Category,row)));
        if(Category=="Cleanup"&&row.Bytes>0)
        {
            long total=(table.ItemsSource as IEnumerable<MaintenanceRow>)?.Sum(x=>x.Bytes>0?x.Bytes.Value:0)??row.Bytes.Value;double share=total>0?(double)row.Bytes.Value/total:1;
            status.Children.Add(Chip(row.Size,"Accent"));
            var track=new Grid{Width=120,Height=6,Margin=new(0,0,8,4),VerticalAlignment=VerticalAlignment.Center,ToolTip=$"{share:P0} of what Cleanup found"};
            track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(share,GridUnitType.Star)});track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1-share,GridUnitType.Star)});
            var back=new Border{CornerRadius=new(3)};back.SetResourceReference(Border.BackgroundProperty,"CardBorder");Grid.SetColumnSpan(back,2);track.Children.Add(back);
            var fill=new Border{CornerRadius=new(3)};fill.SetResourceReference(Border.BackgroundProperty,"Accent");track.Children.Add(fill);
            status.Children.Add(track);
            var percent=new TextBlock{Text=$"{share:P0} of the total found",FontSize=11,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,0,4)};percent.SetResourceReference(TextBlock.ForegroundProperty,"Muted");status.Children.Add(percent);
        }
        void Advice()
        {
            if(row.Recommendation is {Length:>0} advice&&advice!="Not assessed")status.Children.Add(Chip(row.RecommendationLabel,"Accent"));
            if(row.Risk is "Caution" or "High")status.Children.Add(Chip(row.RiskLabel,"Risk"+row.Risk));
        }
        if(Category=="Startup"){status.Children.Add(Chip(row.Type,"Muted"));status.Children.Add(Chip(row.Scope,"Muted"));}
        else if(Category=="Services"){if(row.StartupMode.Length>0)status.Children.Add(Chip(row.StartupMode,"Muted"));Advice();}
        else if(Category=="Windows tweaks"){Advice();if(row.Goal.Length>0)status.Children.Add(Chip(row.Goal,"Muted"));status.Children.Add(Chip(row.Scope,"Muted"));}
        else if(Category=="Windows apps")
        {
            if(row.Type.Length>0)status.Children.Add(Chip(ShortSource(row.Type),"Muted"));
            if(row.NewVersion.Length>0)status.Children.Add(Chip((row.Version.Length>0?row.Version:"?")+" → "+row.NewVersion,"Accent"));
            else if(row.Version.Length>0)status.Children.Add(Chip(row.Version,"Muted"));
            if(row.IsFork)status.Children.Add(Chip("My fork","Accent"));
            if(row.Size.Length>0)status.Children.Add(Chip(row.Size,"Muted"));
        }
        Field("Status",status);
        if(Category=="Windows apps"&&row.Publisher.Length>0)Field("Publisher",FieldBox(row.Publisher));
        // MAINT-99: a dead entry's problem is its missing program, said by Missing and Action; its rule match adds nothing.
        if(Category!="Cleanup"&&row.Guidance.Length>0&&!(Category=="Startup"&&row.Missing.Length>0))Field(Category=="Windows apps"?"Note":"Why",FieldBox(row.Guidance));
        foreach(var (label,value) in DetailLines(Category,row,details))
            if(!(label=="Publisher"&&value==row.Publisher))Field(label,FieldValue(value,label is not ("What" or "About" or "Description")));
        if(signature.Length>0)Field("Signature",Chip(signature,SignatureBrush(signature)));
        if(effect.Length>0)Field("Action",FieldBox(effect,true));
    }
    void SecurityDetail(MaintenanceRow row,string access)
    {
        ClearFields();
        string target=row.Details.Split('\n')[0];var windows=MaintenanceSecurity.WindowsDescription(target);
        string reason=MaintenanceSecurity.Reason(row.RuleId);
        if(reason.Length>0)Field("Why",FieldBox(reason));
        if(windows is {} policy)Field("Windows",FieldBox((policy.Name.Length>0?policy.Name+": ":"")+policy.Text,true));
        string severity=row.Details.Split(" · ").Select(p=>p.Trim()).FirstOrDefault(p=>p.StartsWith("severity ",StringComparison.Ordinal))??"";if(severity.Length>0)severity=severity[9..];
        var result=new WrapPanel{Margin=new(0,3,0,0)};
        result.Children.Add(Chip(row.State,row.State==MaintenanceSecurity.NotMet?"TransferWarn":row.State==MaintenanceSecurity.Met?"Accent":"Muted"));
        if(severity.Length>0)result.Children.Add(Chip(severity+" severity","Muted"));
        var values=new TextBlock{Text=$"Current {row.Current} · recommended {row.Expected}",VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,4)};result.Children.Add(values);
        Field("Result",result);
        Field("Checks",FieldBox(target,true));
        Field("Notes",FieldBox(access,true));
    }
    readonly Dictionary<string,string> packageDetails=new();string detailKey;CancellationTokenSource detailCts;
#if DEBUG
    internal Func<MaintenanceRow,CancellationToken,Task<string>> LoadPackageDetailsLoaderForVerification;
    internal Task LoadPackageDetailsForVerification(MaintenanceRow row)=>LoadPackageDetails(row);
    internal string PackageDetailsCachedForVerification(MaintenanceRow row)=>packageDetails.GetValueOrDefault(PackageKey(row));
#endif
    static string PackageKey(MaintenanceRow row)=>row.Id+"|"+row.Version+"|"+row.NewVersion;
    /// Ends the read of a package that is not the selected one any more (#893).
    void StopDetails(string keep=null){if(detailKey!=keep)detailCts?.Cancel();}
    async Task LoadPackageDetails(MaintenanceRow row)
    {
        string key=PackageKey(row);
        if(detailKey==key&&detailCts!=null&&!detailCts.IsCancellationRequested)return;
        detailCts?.Cancel();
        var cts=new CancellationTokenSource();detailKey=key;detailCts=cts;
        try
        {
#if DEBUG
            var loader=LoadPackageDetailsLoaderForVerification;
            packageDetails[key]=loader!=null?await loader(row,cts.Token):await packages.LoadDetailsTextAsync(row,cts.Token);
#else
            packageDetails[key]=await packages.LoadDetailsTextAsync(row,cts.Token);
#endif
        }
        catch(OperationCanceledException){return;}
        finally{if(ReferenceEquals(detailCts,cts)){detailCts=null;detailKey=null;}cts.Dispose();}
        if(!disposed&&Category=="Windows apps"&&table.SelectedItem is MaintenanceRow selected&&PackageKey(selected)==key)Explain();
    }
    async Task Sign(InstalledApp app)
    {
        string result;
        try{result=await Task.Run(()=>MaintenanceApps.Signature(app));}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentException or System.Security.Cryptography.CryptographicException){result="The uninstaller's signature could not be checked: "+error.Message;}
        signatures[app.Id]=result;
        if(!disposed&&Category=="Windows apps"&&(table.SelectedItem as MaintenanceRow)?.Id==app.Id)Explain();
    }
    void SortRows()
    {
        var sort=sorts.GetValueOrDefault(Category,(Property:"Name",Direction:ListSortDirection.Ascending));
        if(table.ItemsSource!=null)
        {
            var view=CollectionViewSource.GetDefaultView(table.ItemsSource);
            using(view.DeferRefresh())
            {
                view.Filter=item=>Category=="Cleanup"||item is MaintenanceRow row&&Matches(row);
                view.GroupDescriptions.Clear();if(Category is "Windows tweaks" or "Windows apps")view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));
                if(Category=="Security check")view.GroupDescriptions.Add(new PropertyGroupDescription("Group"){CustomSort=SecurityGroups.Order});
                view.SortDescriptions.Clear();view.SortDescriptions.Add(new(sort.Property,sort.Direction));
                if(sort.Property!="Name")view.SortDescriptions.Add(new("Name",ListSortDirection.Ascending));
                view.SortDescriptions.Add(new("Id",ListSortDirection.Ascending));
            }
        }
        foreach(var (property,parts) in headers)
        {
            bool active=property==sort.Property;string direction=sort.Direction==ListSortDirection.Ascending?"Ascending":"Descending";
            parts.Arrow.Text=active?(sort.Direction==ListSortDirection.Ascending?"⌃":"⌄"):"";
            AutomationProperties.SetItemStatus(parts.Header,active?direction:"");parts.Header.ToolTip="Sort by "+AutomationProperties.GetName(parts.Header)+(active?" · "+direction:"");
        }
    }
    void Columns()
    {
        headers.Clear();
        var view=new GridView();var columns=new List<(string Header,string Property,double Width)>{("Name","Name",230)};
        if(Category=="Windows apps")columns.AddRange([("Publisher","Publisher",170),("Version","Version",110),("Source","Type",130),("State","State",100),("Size","Size",90),("Installed","Installed",100)]);
        else if(Category=="Security check"){columns[0]=("Setting","Name",270);columns.AddRange([("Category","Type",130),("Current","Current",140),("Recommended","Expected",110),("Result","State",100),("Why","Guidance",WhyMinimum)]);}
        else
        {
            if(Category=="Startup")columns.Add(("Type","Type",150));
            if(Category=="Services")columns.Add(("Service name","Type",180));else columns.Add(("Scope","Scope",110));
            columns.Add(("State","State",130));
            if(Category=="Windows tweaks")columns.Add(("Recommendation","RecommendationLabel",210));
            if(Category=="Services")columns.Add(("Startup type","StartupMode",160));else if(Category=="Cleanup")columns.Add(("Size","Size",95));
        }
        // MAINT-98: Startup shows where each entry lives; the explanation below the table keeps the details.
        if(Category=="Startup")columns.Add(("Location","Location",600));else if(Category!="Security check")columns.Add(("Details","Details",600));
        foreach(var column in columns)
        {
            string property=column.Property=="Size"?"Bytes":column.Property;
            var arrow=new TextBlock{Width=14,Margin=new(6,0,0,0),VerticalAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Center};
            var caption=new StackPanel{Orientation=Orientation.Horizontal};caption.Children.Add(new TextBlock{Text=column.Header});caption.Children.Add(arrow);
            var header=new GridViewColumnHeader{Content=caption,Tag=property,Focusable=true};AutomationProperties.SetName(header,column.Header);headers[property]=(header,arrow);
            // All categories use the same compact rows and selected detail well.
            // Service dependencies/account/path are multiline secondary content.
            if(column.Property=="RecommendationLabel"){view.Columns.Add(new(){Header=header,CellTemplate=RecommendationCell(),Width=column.Width});continue;}
            // MAINT-92: State and Result with a semantic dot, Size over a bar in proportion to the largest row.
            if(column.Property=="State"){view.Columns.Add(new(){Header=header,CellTemplate=MaintenanceCells.StatusCell(Category,"State"),Width=column.Width});continue;}
            if(column.Property=="Size"){var sized=new GridViewColumn{Header=header,Width=column.Width};sized.CellTemplate=MaintenanceCells.SizeCell(sized,()=>MaintenanceCells.Largest(table));view.Columns.Add(sized);continue;}
            if(column.Property=="Guidance"||Category=="Security check"&&column.Property=="Name"){view.Columns.Add(new(){Header=header,CellTemplate=TrimmedCell(column.Property),Width=column.Width});continue;}
            view.Columns.Add(new(){Header=header,DisplayMemberBinding=new Binding(column.Property=="Details"?"Summary":column.Property),Width=column.Width});
        }
        table.View=view;SortRows();FitWhy();
    }
    // MAINT-91: the Why column takes the table width the other columns leave, so it is visible without scrolling.
    const double WhyMinimum=220;
    void FitWhy()
    {
        if(Category!="Security check"||table.View is not GridView view||view.Columns.Count==0||table.ActualWidth<=0)return;
        double others=view.Columns.Take(view.Columns.Count-1).Sum(c=>double.IsNaN(c.Width)?c.ActualWidth:c.Width);
        view.Columns[^1].Width=Math.Max(WhyMinimum,Math.Floor(table.ActualWidth-others-SystemParameters.VerticalScrollBarWidth-12));
    }
    // MAINT-91: long text on one line, cut with an ellipsis; the whole text is the tooltip and the detail field.
    static DataTemplate TrimmedCell(string property)
    {
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding(property));text.SetBinding(ToolTipProperty,new Binding(property));
        text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
        return new DataTemplate{VisualTree=text};
    }
    // Recommendation plus a coloured risk marker; the symbol and word carry the level without colour (MAINT-26).
    static DataTemplate RecommendationCell()
    {
        var panel=new FrameworkElementFactory(typeof(StackPanel));panel.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
        var advice=new FrameworkElementFactory(typeof(TextBlock));advice.SetBinding(TextBlock.TextProperty,new Binding("RecommendationLabel"));panel.AppendChild(advice);
        var risk=new FrameworkElementFactory(typeof(TextBlock));risk.SetBinding(TextBlock.TextProperty,new Binding("RiskLabel"));
        risk.SetValue(MarginProperty,new Thickness(8,0,0,0));risk.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);
        var style=new Style(typeof(TextBlock));
        foreach(var level in new[]{"Caution","High"})
        {var trigger=new DataTrigger{Binding=new Binding("Risk"),Value=level};trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty,new DynamicResourceExtension("Risk"+level)));style.Triggers.Add(trigger);}
        risk.SetValue(StyleProperty,style);panel.AppendChild(risk);
        return new DataTemplate{VisualTree=panel};
    }
    // Audit issue 141: the shared queue outlives this window, so its handlers are removed here.
    Action onQueueChanged;
    public async ValueTask DisposeAsync(){disposed=true;detailCts?.Cancel();detailCts?.Dispose();detailCts=null;detailKey=null;packages.Queue.Changed-=onQueueChanged;packages.Detach();updateView.Retire();await Hide();reading.Dispose();}
}
