using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// CTRLD-06: one group in the Explorer (a domain, reason, app, country or device) or one country in the Map's list.
public sealed class ControlDGroupRow
{
    const double BarWidth=120;
    public string Key{get;init;}
    public string Name{get;init;}
    public int Questions{get;init;}
    public int Blocked{get;init;}
    public int Allowed{get;init;}
    public int Redirected{get;init;}
    public int Failed{get;init;}
    public int Domains{get;init;}
    public long LastAt{get;init;}
    public string Top{get;init;}="";
    public string QuestionsText=>Questions.ToString("N0",CultureInfo.CurrentCulture);
    public string DomainsText=>Domains.ToString("N0",CultureInfo.CurrentCulture);
    public string BlockedText=>Questions==0?"":$"{100.0*Blocked/Questions:0.#}%";
    public string Last=>LastAt==0?"":DateTimeOffset.FromUnixTimeMilliseconds(LastAt).ToLocalTime().ToString("g",CultureInfo.CurrentCulture);
    double Part(int n)=>Questions==0?0:BarWidth*n/Questions;
    public double BlockedWidth=>Part(Blocked);
    public double AllowedWidth=>Part(Allowed);
    public double RedirectedWidth=>Part(Redirected);
    public double FailedWidth=>Part(Failed);
    public string Tip=>$"{Name}: {Questions:N0} questions · {Allowed:N0} allowed, {Blocked:N0} blocked, {Redirected:N0} redirected"+(Failed>0?$", {Failed:N0} failed":"");
}

// CTRLD-06: one filter, service, option or rule in the Policy view; its state is Protect's pill.
public sealed class ControlDPolicyRow
{
    public string Name{get;init;}
    public string Group{get;init;}="";
    public string Detail{get;init;}="";
    public string State{get;init;}
    // The pill's tint: blocked red, allowed green, redirected accent, failed muted (off).
    public string Tone{get;init;}
    public bool Editable{get;init;}
    public string Value{get;set;}="";
    public Visibility ValueShown=>Editable?Visibility.Visible:Visibility.Collapsed;
    public Visibility DetailShown=>Editable?Visibility.Collapsed:Visibility.Visible;
    public string StateName=>$"{Name}: {State}";
    public string StateTip=>$"{State}. Click to change it at Control D.";
    internal object Item{get;init;}
}

internal sealed partial class PerformancePanel
{
    int controldMode,controldSection,controldPolicyVersion;
    readonly Button[] controldModes=[new(),new(),new(),new()],controldSections=[new(),new(),new(),new()];
    Border controldDecisionPill,controldSectionPill;
    ControlDToolbarPanel controldToolbar;StackPanel controldMiddle,controldRight;Viewbox controldMiddleBox;bool controldFitQueued,controldLabelsShown=true;double controldLabelledWidth;
    readonly ComboBox controldGroupBy=new(){MinWidth=130,MinHeight=32};
    readonly Button controldExport=new();
    readonly ListView controldExplorer=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent,Visibility=Visibility.Collapsed};
    readonly Grid controldMapHost=new(){Visibility=Visibility.Collapsed};
    readonly NetworkMap controldMap=new();
    readonly ListView controldCountries=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent,Width=380};
    readonly ListView controldPolicyList=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent,Visibility=Visibility.Collapsed};
    ControlDGroupRow[] controldGroups=[],controldCountryRows=[];
    ControlDPolicy controldPolicy;string controldPolicyError;bool controldPolicyReading;
    Task controldPolicyLoad=Task.CompletedTask;
    static readonly string[] ControlDGroupNames={"Domain","Reason","App","Country","Device"};
    static readonly string[] ControlDSectionNames={"Filters","Services","Options","Rules"};
    static readonly string[] ControlDModeNames={"Log","Explorer","Map","Policy"};
#if DEBUG
    internal void ControlDModeForVerification(int mode)=>controldModes[mode].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal void ControlDGroupByForVerification(int index)=>controldGroupBy.SelectedIndex=index;
    internal ControlDGroupRow[] ControlDGroupsForVerification=>controldExplorer.ItemsSource as ControlDGroupRow[]??[];
    internal string ControlDCsvForVerification=>ControlDCsv();
    internal ControlDGroupRow[] ControlDCountriesForVerification=>controldCountries.ItemsSource as ControlDGroupRow[]??[];
    internal NetworkMap ControlDMapForVerification=>controldMap;
    internal void ControlDSectionForVerification(int index)=>controldSections[index].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal ControlDPolicyRow[] ControlDPolicyRowsForVerification=>controldPolicyList.ItemsSource as ControlDPolicyRow[]??[];
    internal Task ControlDPolicyLoadForVerification=>controldPolicyLoad;
    internal string ControlDPolicyMenuAppliesForVerification(ControlDPolicyRow row)=>ControlDPolicyMenu(row).FirstOrDefault(i=>Equals(i.Tag,ControlDAppliesTag))?.Header as string;
    internal (string Header,bool Enabled,bool Checked)[] ControlDPolicyMenuForVerification(ControlDPolicyRow row)=>ControlDPolicyMenu(row).Where(i=>!Equals(i.Tag,ControlDAppliesTag)).Select(i=>(i.Header as string,i.IsEnabled,i.IsChecked)).ToArray();
    internal Task ControlDPolicyChangeForVerification(ControlDPolicyRow row,string header)
    {
        var item=ControlDPolicyMenu(row).First(i=>i.Header as string==header);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));return controldChange;
    }
    internal Task ControlDPolicyValueForVerification(ControlDPolicyRow row,string value){row.Value=value;return controldChange=ChangeControlDValueAsync(row);}
    internal bool[] ControlDToolbarForVerification=>[controldDecisionPill.Visibility==Visibility.Visible,controldSectionPill.Visibility==Visibility.Visible,
        controldRange.Visibility==Visibility.Visible,controldGroupBy.Visibility==Visibility.Visible,controldExport.Visibility==Visibility.Visible];
    // The toolbar's search, middle pills and right group side by side without overlapping, at the bar's current width.
    internal bool ControlDBarFitsForVerification
    {
        get
        {
            double Left(FrameworkElement e)=>e.TranslatePoint(new Point(0,0),controldToolbar).X;
            // The right group ends inside the window, not past the panel's edge where it would be clipped.
            var root=(FrameworkElement)Window.GetWindow(controldToolbar).Content;
            double end=controldRight.TranslatePoint(new Point(controldRight.ActualWidth,0),root).X;
            return controldToolbar.ActualWidth>0&&end<=root.ActualWidth+0.5&&Left(controldSearch)+controldSearch.ActualWidth<=Left(controldMiddleBox)+0.5&&Left(controldMiddleBox)+controldMiddleBox.ActualWidth<=Left(controldRight)+0.5;
        }
    }
    // The icon-only decision for a given room between the search and the right group, as the toolbar's fit makes it.
    internal bool ControlDLabelsForRoomForVerification(double room){FitControlDLabels(room);return controldLabelsShown;}
    internal void ControlDRefitForVerification()=>FitControlDLabels(controldToolbar.Room);
    internal bool ControlDLabelsShownForVerification=>controldLabelsShown;
    internal string ControlDBarLayoutForVerification=>$"bar {controldToolbar.ActualWidth:0}, search {controldSearch.ActualWidth:0}, room {controldToolbar.Room:0}, window {((FrameworkElement)Window.GetWindow(controldToolbar).Content).ActualWidth:0}, right ends at {controldRight.TranslatePoint(new Point(controldRight.ActualWidth,0),(FrameworkElement)Window.GetWindow(controldToolbar).Content).X:0}, pills {controldMiddle.DesiredSize.Width:0} shown at {controldMiddleBox.ActualWidth:0}, right {controldRight.ActualWidth:0}, labels {controldLabelsShown}";
    internal void ControlDDoubleClickForVerification(ControlDGroupRow row)=>OpenControlDGroup(row);
    internal string ControlDSearchTextForVerification=>controldSearch.Text;
#endif

    // CTRLD-06: the Log, Explorer, Map and Policy switch as the Traffic Monitor's graph, columns and map pill (NET-27),
    // beside the decision pill; Policy puts its section pill in the decision pill's place.
    void BuildControlDViews(ControlDToolbarPanel bar,Border decisions)
    {
        controldDecisionPill=decisions;
        var middle=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(8,0,8,6)};
        bar.Children.Remove(decisions);decisions.Margin=new Thickness(8,0,0,0);
        string[] glyphs={"","","",""};
        string[] tips={"Log: every decision, newest first, with the graph","Explorer: the decisions grouped by domain, reason, app, country or device",
            "Map: the countries Control D's answers point to","Policy: the profile's filters, services, options and rules, switched at Control D"};
        for(int i=0;i<controldModes.Length;i++){int index=i;NetworkSegment(controldModes[i],glyphs[i],null,tips[i]);controldModes[i].Click+=(_,_)=>ShowControlDMode(index);}
        var modes=NetworkPill(controldModes);middle.Children.Add(modes);middle.Children.Add(decisions);
        string[] sectionGlyphs={"","","",""};
        for(int i=0;i<controldSections.Length;i++)
        {
            int index=i;NetworkSegment(controldSections[i],sectionGlyphs[i],ControlDSectionNames[i],"The profile's "+ControlDSectionNames[i].ToLowerInvariant());
            controldSections[i].Click+=(_,_)=>{controldSection=index;MarkControlDViews();ShowControlDPolicy();};
        }
        controldSectionPill=NetworkPill(controldSections);controldSectionPill.Margin=new Thickness(8,0,0,0);controldSectionPill.Visibility=Visibility.Collapsed;middle.Children.Add(controldSectionPill);
        // The pills shrink, never overlap, when even their icons need more than the room between the search and the right group.
        var box=controldMiddleBox=new Viewbox{Child=middle,Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top};
        Grid.SetColumn(box,1);bar.Children.Add(box);controldToolbar=bar;controldMiddle=middle;
        // Explorer: group by and Export at the right, before the endpoint, as the Traffic Monitor's Export in Columns.
        var right=controldRight=bar.Children.OfType<StackPanel>().First(p=>Grid.GetColumn(p)==2);
        controldSearch.Width=220;
        bar.SizeChanged+=(_,e)=>{if(e.WidthChanged)FitControlDBar();};
        controldGroupBy.ItemsSource=ControlDGroupNames.Select(n=>"By "+n.ToLowerInvariant()).ToArray();controldGroupBy.SelectedIndex=0;controldGroupBy.Margin=new Thickness(6,0,0,6);
        controldGroupBy.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(controldGroupBy,"Group the decisions");controldGroupBy.ToolTip="Group the decisions by domain, reason, app, country or device";
        controldGroupBy.SelectionChanged+=(_,_)=>ShowControlD();controldGroupBy.Visibility=Visibility.Collapsed;right.Children.Insert(0,controldGroupBy);
        NetworkToggle(controldExport,"","Export the groups as a CSV file");controldExport.FontFamily=new("Segoe Fluent Icons");controldExport.Width=controldExport.MinWidth=32;controldExport.Padding=new Thickness(0);
        controldExport.Margin=new Thickness(6,0,0,6);controldExport.Click+=(_,_)=>ExportControlD();controldExport.Visibility=Visibility.Collapsed;right.Children.Insert(1,controldExport);
        controldEndpoint.SelectionChanged+=(_,_)=>{if(!controldShowing&&controldMode==3)LoadControlDPolicy();};

        // Explorer: the groups with their questions per decision as a bar, newest last-asked.
        controldExplorer.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(controldExplorer,"Control D decisions grouped");
        controldExplorer.ItemContainerStyle=ControlDItemStyle("Tip");
        var explorer=new GridView{AllowsColumnReorder=false};
        explorer.Columns.Add(new GridViewColumn{Header="Domain",CellTemplate=TextCell("Name"),Width=300});
        explorer.Columns.Add(new GridViewColumn{Header="Questions",CellTemplate=TextCell("QuestionsText"),Width=90});
        explorer.Columns.Add(new GridViewColumn{Header="Decisions",CellTemplate=ControlDBarCell(),Width=150});
        explorer.Columns.Add(new GridViewColumn{Header="Blocked",CellTemplate=TextCell("BlockedText"),Width=80});
        explorer.Columns.Add(new GridViewColumn{Header="Domains",CellTemplate=TextCell("DomainsText"),Width=80});
        explorer.Columns.Add(new GridViewColumn{Header="Last asked",CellTemplate=TextCell("Last"),Width=150});
        controldExplorer.View=explorer;
        controldExplorer.MouseDoubleClick+=(_,e)=>{if(ItemsControl.ContainerFromElement(controldExplorer,e.OriginalSource as DependencyObject) is ListViewItem {DataContext:ControlDGroupRow row})OpenControlDGroup(row);};
        Grid.SetRow(controldExplorer,3);controldPage.Children.Add(controldExplorer);

        // Map: the world map with the countries' list at its right.
        controldMapHost.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});controldMapHost.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var mapArea=new Grid{MinHeight=260};mapArea.Children.Add(controldMap);
        var zoomIn=NetworkSegment(new Button(),"",null,"Zoom in");zoomIn.Click+=(_,_)=>controldMap.ZoomBy(1.25);
        var zoomOut=NetworkSegment(new Button(),"",null,"Zoom out");zoomOut.Click+=(_,_)=>controldMap.ZoomBy(0.8);
        var zoom=NetworkPill(zoomIn,zoomOut);zoom.HorizontalAlignment=HorizontalAlignment.Right;zoom.VerticalAlignment=VerticalAlignment.Bottom;zoom.Margin=new Thickness(0,0,0,10);mapArea.Children.Add(zoom);
        controldMapHost.Children.Add(mapArea);
        AutomationProperties.SetName(controldMap,"Control D answers on the world map");
        controldMap.Describe=(code,c)=>NetworkGeo.Name(code)+(code==controldMap.Home?" · home":"")+(c==null?"\nNo answers in this range"
            :$"\n{c.In:N0} question{(c.In==1?"":"s")} · {c.Hosts:N0} domain{(c.Hosts==1?"":"s")}"+(c.TopHosts.Length>0?"\n"+string.Join("\n",c.TopHosts):""));
        controldMap.CountryClicked+=(code,_)=>
        {
            var row=controldCountryRows.FirstOrDefault(r=>r.Key==code);if(row==null)return;
            controldCountries.SelectedItem=row;controldCountries.ScrollIntoView(row);
        };
        controldCountries.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(controldCountries,"Countries of Control D's answers");
        controldCountries.ItemContainerStyle=ControlDItemStyle("Tip");controldCountries.Margin=new Thickness(8,0,0,0);
        var countries=new GridView{AllowsColumnReorder=false};
        countries.Columns.Add(new GridViewColumn{Header="Country",CellTemplate=TextCell("Name"),Width=130});
        countries.Columns.Add(new GridViewColumn{Header="Questions",CellTemplate=TextCell("QuestionsText"),Width=80});
        countries.Columns.Add(new GridViewColumn{Header="Decisions",CellTemplate=ControlDBarCell(),Width=140});
        controldCountries.View=countries;
        controldCountries.MouseDoubleClick+=(_,e)=>{if(ItemsControl.ContainerFromElement(controldCountries,e.OriginalSource as DependencyObject) is ListViewItem {DataContext:ControlDGroupRow row})OpenControlDGroup(row,3);};
        Grid.SetColumn(controldCountries,1);controldMapHost.Children.Add(controldCountries);
        Grid.SetRow(controldMapHost,3);controldPage.Children.Add(controldMapHost);

        // Policy: one list whose columns are named for the section.
        controldPolicyList.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(controldPolicyList,"Control D profile");
        var policyItem=new Style(typeof(ListViewItem)){BasedOn=Application.Current?.TryFindResource(typeof(ListViewItem)) as Style};
        policyItem.Setters.Add(new Setter(AutomationProperties.NameProperty,new Binding("StateName")));controldPolicyList.ItemContainerStyle=policyItem;
        VirtualizingPanel.SetIsVirtualizing(controldPolicyList,true);VirtualizingPanel.SetVirtualizationMode(controldPolicyList,VirtualizationMode.Recycling);
        var policy=new GridView{AllowsColumnReorder=false};
        policy.Columns.Add(new GridViewColumn{Header="Name",CellTemplate=TextCell("Name"),Width=260});
        policy.Columns.Add(new GridViewColumn{Header="State",CellTemplate=ControlDPolicyStateCell(),Width=170});
        policy.Columns.Add(new GridViewColumn{Header="Kind",CellTemplate=TextCell("Group"),Width=160});
        policy.Columns.Add(new GridViewColumn{Header="Description",CellTemplate=ControlDPolicyDetailCell(),Width=460});
        controldPolicyList.View=policy;
        controldPolicyList.ContextMenu=new ContextMenu();
        controldPolicyList.ContextMenuOpening+=(_,e)=>
        {
            if(ItemsControl.ContainerFromElement(controldPolicyList,e.OriginalSource as DependencyObject) is not ListViewItem {DataContext:ControlDPolicyRow row}){e.Handled=true;return;}
            controldPolicyList.ContextMenu.Items.Clear();
            foreach(var menuItem in ControlDPolicyMenu(row))controldPolicyList.ContextMenu.Items.Add(menuItem);
        };
        Grid.SetRow(controldPolicyList,3);controldPage.Children.Add(controldPolicyList);
        MarkControlDViews();
    }

    static Style ControlDItemStyle(string name)
    {
        var item=new Style(typeof(ListViewItem)){BasedOn=Application.Current?.TryFindResource(typeof(ListViewItem)) as Style};
        item.Setters.Add(new Setter(AutomationProperties.NameProperty,new Binding(name)));item.Setters.Add(new Setter(ToolTipProperty,new Binding(name)));
        return item;
    }

    // The questions per decision as one bar: allowed, blocked, redirected and failed, in the decision colors.
    static DataTemplate ControlDBarCell()
    {
        var row=new FrameworkElementFactory(typeof(StackPanel));row.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);row.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        foreach(var (width,tone) in new[]{("AllowedWidth","NetworkAllowed"),("BlockedWidth","RiskHigh"),("RedirectedWidth","Accent"),("FailedWidth","Muted")})
        {
            var part=new FrameworkElementFactory(typeof(Border));part.SetValue(FrameworkElement.HeightProperty,6d);part.SetBinding(FrameworkElement.WidthProperty,new Binding(width));
            part.SetResourceReference(Border.BackgroundProperty,tone);row.AppendChild(part);
        }
        return new DataTemplate{VisualTree=row};
    }

    DataTemplate ControlDPolicyStateCell()
    {
        var button=new FrameworkElementFactory(typeof(Button));
        button.SetValue(StyleProperty,PillStyle(false));button.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);
        button.SetBinding(ContentControl.ContentProperty,new Binding("State"));button.SetBinding(FrameworkElement.TagProperty,new Binding("Tone"));
        button.SetBinding(FrameworkElement.ToolTipProperty,new Binding("StateTip"));button.SetBinding(AutomationProperties.NameProperty,new Binding("StateName"));
        button.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent,new RoutedEventHandler((sender,_)=>
        {
            if(sender is not FrameworkElement pill||pill.DataContext is not ControlDPolicyRow row)return;
            var menu=new ContextMenu{PlacementTarget=pill,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            foreach(var menuItem in ControlDPolicyMenu(row))menu.Items.Add(menuItem);
            menu.IsOpen=true;
        }));
        return new DataTemplate{VisualTree=button};
    }

    // The description, or for an option that takes a value an edit box: Enter sets the value at Control D.
    DataTemplate ControlDPolicyDetailCell()
    {
        var grid=new FrameworkElementFactory(typeof(Grid));
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("Detail"));text.SetBinding(FrameworkElement.ToolTipProperty,new Binding("Detail"));
        text.SetBinding(UIElement.VisibilityProperty,new Binding("DetailShown"));text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        grid.AppendChild(text);
        var box=new FrameworkElementFactory(typeof(TextBox));box.SetBinding(TextBox.TextProperty,new Binding("Value"){Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged});
        box.SetBinding(UIElement.VisibilityProperty,new Binding("ValueShown"));box.SetResourceReference(StyleProperty,"AuxiliaryText");box.SetValue(FrameworkElement.MinWidthProperty,160d);
        box.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);box.SetValue(FrameworkElement.ToolTipProperty,"The option's value; Enter sets it at Control D");
        box.SetValue(FrameworkElement.TagProperty,"Value");box.SetValue(AutomationProperties.NameProperty,"Option value");
        box.AddHandler(UIElement.KeyDownEvent,new KeyEventHandler((sender,e)=>
        {
            if(e.Key!=Key.Enter||sender is not FrameworkElement {DataContext:ControlDPolicyRow row})return;
            e.Handled=true;if(controldChange.IsCompleted)controldChange=ChangeControlDValueAsync(row);
        }));
        grid.AppendChild(box);
        return new DataTemplate{VisualTree=grid};
    }

    void MarkControlDViews()
    {
        for(int i=0;i<controldModes.Length;i++){controldModes[i].Tag=i==controldMode?"on":null;AutomationProperties.SetItemStatus(controldModes[i],i==controldMode?"Selected":"");}
        for(int i=0;i<controldSections.Length;i++){controldSections[i].Tag=i==controldSection?"on":null;AutomationProperties.SetItemStatus(controldSections[i],i==controldSection?"Selected":"");}
    }

    void ShowControlDMode(int mode)
    {
        controldMode=mode;MarkControlDViews();
        ((FrameworkElement)controldChart.Parent).Visibility=mode==0?Visibility.Visible:Visibility.Collapsed;
        controldList.Visibility=mode==0?Visibility.Visible:Visibility.Collapsed;
        controldExplorer.Visibility=mode==1?Visibility.Visible:Visibility.Collapsed;
        controldMapHost.Visibility=mode==2?Visibility.Visible:Visibility.Collapsed;
        controldPolicyList.Visibility=mode==3?Visibility.Visible:Visibility.Collapsed;
        controldDecisionPill.Visibility=mode==3?Visibility.Collapsed:Visibility.Visible;
        controldSectionPill.Visibility=mode==3?Visibility.Visible:Visibility.Collapsed;
        controldRange.Visibility=mode==3?Visibility.Collapsed:Visibility.Visible;
        controldEndpoint.Visibility=mode!=3&&ControlDCollector.CachedAccount()?.Endpoints.Length>1?Visibility.Visible:Visibility.Collapsed;
        controldProfile.Visibility=mode==3&&controldProfile.Items.Count>1?Visibility.Visible:Visibility.Collapsed;
        controldGroupBy.Visibility=controldExport.Visibility=mode==1?Visibility.Visible:Visibility.Collapsed;
        controldSearch.Tag=mode==3?"Search name, category or description":"Search domain, app or device";
        if(mode==3)LoadControlDPolicy();else ShowControlD();
        ShowControlDLabels(true);FitControlDBar();
    }

    // The toolbar never overlaps: the search and the right group (Group by, Export, endpoint, range) keep their
    // widths and the pills are centred in the room between them. When that room is too narrow for the pills
    // with their labels, the decision and section pills show their icons only, named in tooltips; the labels
    // return once the room fits their remembered width. It runs after layout, never inside a measure.
    void FitControlDBar()
    {
        if(controldToolbar==null||controldFitQueued)return;
        controldFitQueued=true;
        Dispatcher.BeginInvoke(()=>
        {
            controldFitQueued=false;
            if(controldToolbar.ActualWidth<=0)return;
            FitControlDLabels(controldToolbar.Room);
        },System.Windows.Threading.DispatcherPriority.Background);
    }
    void FitControlDLabels(double room)
    {
        // The pills' own widths: measured unconstrained inside the Viewbox.
        double middle=controldMiddle.Margin.Left+controldMiddle.Margin.Right
            +controldMiddle.Children.OfType<FrameworkElement>().Where(c=>c.Visibility!=Visibility.Collapsed).Sum(c=>c.DesiredSize.Width);
        if(controldLabelsShown){if(middle>room){controldLabelledWidth=middle;ShowControlDLabels(false);}}
        else if(controldLabelledWidth+60<=room)ShowControlDLabels(true);
    }
    void ShowControlDLabels(bool show)
    {
        foreach(var button in controldPills.Concat(controldSections))
        {
            if(button.Content is not StackPanel{Children.Count:2} content)continue;
            content.Children[1].Visibility=show?Visibility.Visible:Visibility.Collapsed;
            button.ToolTip=show?null:AutomationProperties.GetName(button);
        }
        controldLabelsShown=show;controldSearch.Width=show?220:160;
    }

    // CTRLD-06: a double-click on a group opens the Log searched for it (Country by its code).
    void OpenControlDGroup(ControlDGroupRow row,int? group=null)
    {
        if((group??controldGroupBy.SelectedIndex)==3)controldSearch.Text="country:"+row.Key;else controldSearch.Text=row.Key;
        ShowControlDMode(0);
    }

    static string ControlDGroupKey(ControlDRow row,int group)=>group switch{1=>row.Reason,2=>row.App,3=>row.Country,4=>row.Device,_=>row.Domain};

    static ControlDGroupRow[] ControlDGroupRows(IEnumerable<ControlDRow> rows,Func<ControlDRow,string> key,Func<string,string> name,int top=0)=>
        rows.GroupBy(key,StringComparer.OrdinalIgnoreCase).Select(g=>
        {
            int Sum(int c)=>g.Where(r=>r.Class==c).Sum(r=>r.Count);
            return new ControlDGroupRow{Key=g.Key,Name=name(g.Key),Questions=g.Sum(r=>r.Count),Blocked=Sum(0),Allowed=Sum(1),Redirected=Sum(2),Failed=Sum(3),
                Domains=g.Select(r=>r.Domain).Distinct(StringComparer.OrdinalIgnoreCase).Count(),LastAt=g.Max(r=>r.At),
                Top=top==0?"":string.Join(", ",g.GroupBy(r=>r.Domain,StringComparer.OrdinalIgnoreCase).OrderByDescending(d=>d.Sum(r=>r.Count)).ThenBy(d=>d.Key,StringComparer.OrdinalIgnoreCase).Take(top).Select(d=>d.Key))};
        }).OrderByDescending(r=>r.Questions).ThenBy(r=>r.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();

    // CTRLD-06: the Explorer and the Map follow the log's pill, search, endpoint, range and window.
    void ShowControlDViews(ControlDRow[] shown)
    {
        if(controldMode==1)
        {
            int group=Math.Max(0,controldGroupBy.SelectedIndex);
            ((GridView)controldExplorer.View).Columns[0].Header=ControlDGroupNames[group];
            controldGroups=ControlDGroupRows(shown,r=>ControlDGroupKey(r,group),key=>group==3?(key.Length==0?"No country":NetworkGeo.Name(key)+" ("+key+")"):key.Length==0?"—":key);
            controldExplorer.ItemsSource=controldGroups;
        }
        else if(controldMode==2)
        {
            controldCountryRows=ControlDGroupRows(shown.Where(r=>r.Country.Length==2),r=>r.Country.ToUpperInvariant(),NetworkGeo.Name,5);
            controldCountries.ItemsSource=controldCountryRows;
            controldMap.Home=NetworkGeo.Home();
            controldMap.Set(controldCountryRows.Select(c=>new NetworkMap.CountryTraffic(c.Key,c.Domains,c.Questions,0,c.Top.Split(", ",StringSplitOptions.RemoveEmptyEntries))).ToArray());
        }
    }

    internal string ControlDCsv()
    {
        var csv=new StringBuilder();
        static string Cell(string v)=>v==null?"":v.IndexOfAny(new[]{',','"','\n','\r'})>=0?"\""+v.Replace("\"","\"\"")+"\"":v;
        void Line(params object[] cells)=>csv.Append(string.Join(",",cells.Select(c=>Cell(Convert.ToString(c,CultureInfo.InvariantCulture))))).Append("\r\n");
        Line(ControlDGroupNames[Math.Max(0,controldGroupBy.SelectedIndex)],"Questions","Allowed","Blocked","Redirected","Failed","Domains","Last asked");
        foreach(var g in controldGroups)Line(g.Key,g.Questions,g.Allowed,g.Blocked,g.Redirected,g.Failed,g.Domains,
            g.LastAt==0?"":DateTimeOffset.FromUnixTimeMilliseconds(g.LastAt).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture));
        return csv.ToString();
    }

    void ExportControlD()
    {
        var dialog=new Microsoft.Win32.SaveFileDialog{Title="Export the Control D groups",Filter="CSV file (*.csv)|*.csv",DefaultExt=".csv",
            FileName=$"Pathweft Control D by {ControlDGroupNames[Math.Max(0,controldGroupBy.SelectedIndex)].ToLowerInvariant()} {DateTime.Now:yyyy-MM-dd HHmm}.csv"};
        if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
        try{File.WriteAllText(dialog.FileName,ControlDCsv(),new UTF8Encoding(true));controldChangeResult=("Exported","NetworkAllowed",$"Saved {controldGroups.Length:N0} groups to {Path.GetFileName(dialog.FileName)}");}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){controldChangeResult=("Not exported","RiskHigh","The export was not saved: "+error.Message);}
        ShowControlD();
    }

    // ---- Policy ----

    void LoadControlDPolicy()
    {
        if(disposed||controldMode!=3)return;
        var account=ControlDCollector.CachedAccount();
        // The chosen profile, else the profile of the chosen device, else the main endpoint's.
        string main=ControlDCollector.MainEndpoint(account);
        string endpoint=(controldProfile.SelectedItem as ControlDProfileChoice)?.Endpoint??(controldEndpoint.SelectedItem as ControlDEndpoint)?.Id??main;
        int version=++controldPolicyVersion;controldPolicyReading=true;ShowControlDPolicy();
        controldPolicyLoad=Read();
        async Task Read()
        {
            ControlDPolicy policy=null;string error=null;
            try
            {
                var token=ControlDApi.Token()??throw new ControlDException("no-token","No Control D token is saved");
                if(endpoint==null)throw new ControlDException("invalid","Control D lists no endpoint yet; Check in Settings › Services › Control D");
                policy=await ControlDPolicyApi.Read(token,endpoint,main,CancellationToken.None);
            }
            catch(ControlDException failure){error=failure.Message;}
            if(version!=controldPolicyVersion||disposed)return;
            controldPolicyReading=false;
            if(policy!=null||controldPolicy?.Endpoint!=endpoint)controldPolicy=policy;
            if(policy!=null)controldProfiles[policy.Endpoint]=(policy.ProfileName,policy.Endpoints);
            controldPolicyError=error;
            if(policy!=null)
            {
                controldProfileFilling=true;
                try
                {
                    if(!(controldProfile.ItemsSource is ControlDProfileChoice[] shown&&shown.Select(c=>c.Profile+"|"+c.Name).SequenceEqual(policy.Profiles.Select(c=>c.Profile+"|"+c.Name))))controldProfile.ItemsSource=policy.Profiles;
                    controldProfile.SelectedItem=policy.Profiles.FirstOrDefault(c=>c.Profile==policy.Profile);
                }
                finally{controldProfileFilling=false;}
                // A picker with one entry says nothing; it hides.
                controldProfile.Visibility=controldMode==3&&policy.Profiles.Length>1?Visibility.Visible:Visibility.Collapsed;
                FitControlDBar();
            }
            ShowControlDPolicy();
        }
    }

    static (string Text,string Tone) ControlDDoName(int? does,int status)=>does is not {} d||status==0?("Off","failed"):d switch{0=>("Blocked","blocked"),1=>("Bypassed","allowed"),_=>(d==2?"Spoofed":"Redirected","redirected")};

    void ShowControlDPolicy()
    {
        if(controldMode!=3)return;
        var policy=controldPolicy;string search=controldSearch.Text.Trim();
        bool Match(params string[] texts)=>search.Length==0||texts.Any(t=>t?.Contains(search,StringComparison.OrdinalIgnoreCase)==true);
        var columns=((GridView)controldPolicyList.View).Columns;
        (columns[0].Header,columns[2].Header,columns[3].Header)=controldSection switch{1=>("Service","Category","Warning"),2=>("Option","Kind","Description or value"),3=>("Domain","Folder","Comment"),_=>("Filter","Kind","Description")};
        ControlDPolicyRow[] rows=policy==null?[]:controldSection switch
        {
            1=>policy.Services.Where(s=>Match(s.Name,s.Category,s.Id)).Select(s=>
            {
                string state=ControlDPolicyChanges.ServiceState(s);var tone=ControlDDoName(s.Do,s.Status).Tone;
                return new ControlDPolicyRow{Name=s.Name,Group=s.Category,Detail=s.Warning,State=state,Tone=tone,Item=s};
            }).ToArray(),
            2=>policy.Options.Where(o=>Match(o.Title,o.Description,o.Id)).Select(o=>new ControlDPolicyRow{Name=o.Title,Group=o.Type=="toggle"?"Switch":"Value",Detail=o.Description,
                State=ControlDPolicyChanges.OptionState(o),Tone=o.On?"redirected":"failed",Editable=o.Type!="toggle",Value=o.Value??o.Default??"",Item=o}).ToArray(),
            3=>policy.Rules.Where(r=>Match(r.Host,r.Comment,FolderName(policy,r))).Select(r=>
            {
                var (text,tone)=ControlDDoName(r.Do,r.Status);
                return new ControlDPolicyRow{Name=r.Host,Group=FolderName(policy,r)??"No folder",Detail=r.Comment??"",State=text,Tone=tone,Item=r};
            }).OrderBy(r=>r.Name,StringComparer.OrdinalIgnoreCase).ToArray(),
            _=>policy.Filters.Where(f=>Match(f.Name,f.Description,f.Id)).Select(f=>new ControlDPolicyRow{Name=f.Name,Group=f.External?"Third-party":"Native",Detail=f.Description,
                State=ControlDPolicyChanges.FilterState(f),Tone=f.On?"redirected":"failed",Item=f}).ToArray(),
        };
        // What is on comes first.
        if(controldSection is 0 or 1 or 2)rows=rows.OrderBy(r=>r.Tone=="failed").ThenBy(r=>controldSection==1?r.Group:"",StringComparer.CurrentCultureIgnoreCase).ThenBy(r=>r.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        controldPolicyList.ItemsSource=rows;
        var pills=new List<MaintenanceStatusBar.Pill>();string note="";
        if(controldPolicyReading)pills.Add(new("Reading the profile…","Muted"));
        if(policy!=null)
        {
            pills.Add(new("Profile "+policy.ProfileName,"Accent"));
            pills.Add(new(policy.Endpoints.Length==1?"Used by "+policy.Endpoints[0]:$"Used by {policy.Endpoints.Length} endpoints","Muted"));
            if(policy.DefaultDo is {} d)pills.Add(new("Default: "+ControlDDoName(d,1).Text,"Muted"));
            pills.Add(new(controldSection switch
            {
                1=>$"{policy.Services.Count(s=>s.Do!=null&&s.Status!=0):N0} of {policy.Services.Length:N0} services with a rule",
                2=>$"{policy.Options.Count(o=>o.On):N0} of {policy.Options.Length:N0} options on",
                3=>$"{policy.Rules.Length:N0} rule{(policy.Rules.Length==1?"":"s")}",
                _=>$"{policy.Filters.Count(f=>f.On):N0} of {policy.Filters.Length:N0} filters on",
            },"Accent"));
            note=policy.Endpoints.Length>1?"Used by "+string.Join(", ",policy.Endpoints):"";
        }
        if(controldPolicyError!=null)pills.Add(new(controldPolicyError,"RiskHigh"));
        if(ControlDChanges.WriteNeeded())pills.Add(new("Write token needed","TransferWarn"));
        if(controldChangeResult.Text!=null){pills.Add(new(controldChangeResult.Text,controldChangeResult.Tone));note=controldChangeResult.Note;}
        controldBar.Show(new(policy==null?"Control D profile":$"Control D profile {policy.ProfileName}: {rows.Length:N0} shown",pills.ToArray(),note));
    }

    static string FolderName(ControlDPolicy policy,ControlDRule rule)=>rule.Group is {} g?policy.Folders.FirstOrDefault(f=>f.Id==g)?.Name??$"Folder {g}":null;

    // CTRLD-06: the pill's menu, as Protect's and the log's: the choices with the current one checked, applied at once.
    MenuItem[] ControlDPolicyMenu(ControlDPolicyRow row)
    {
        bool writeNeeded=ControlDChanges.WriteNeeded();var policy=controldPolicy;
        var items=new List<MenuItem>();
        if(writeNeeded)items.Add(new MenuItem{Header="Write token needed: save one in Settings › Services › Control D",IsEnabled=false});
        void Add(string header,string tip,bool isChecked,Func<Task> change)
        {
            var item=new MenuItem{Header=header,IsChecked=isChecked,IsEnabled=!writeNeeded&&policy!=null&&controldChange.IsCompleted,ToolTip=writeNeeded?"Write token needed: "+tip:tip};
            AutomationProperties.SetName(item,header);item.Click+=(_,_)=>controldChange=change();items.Add(item);
        }
        if(policy==null)return items.ToArray();
        // CTRLD-14: a change applies to the profile, so to every device using it; the menu names them first.
        items.Insert(0,new MenuItem{Header=ControlDAppliesTo(policy),IsEnabled=false,Tag=ControlDAppliesTag});
        string profile=policy.Profile;
        switch(row.Item)
        {
            case ControlDFilter f:
                if(f.Levels.Length>0)foreach(var (id,title) in f.Levels)
                    Add(title,$"Turn {f.Name} on at the {title} level",f.On&&f.Level==title,()=>RunControlDPolicy(f.Name,()=>ControlDPolicyChanges.Filter(profile,f,id,true)));
                else Add("On",$"Turn {f.Name} on",f.On,()=>RunControlDPolicy(f.Name,()=>ControlDPolicyChanges.Filter(profile,f,null,true)));
                Add("Off",$"Turn {f.Name} off",!f.On,()=>RunControlDPolicy(f.Name,()=>ControlDPolicyChanges.Filter(profile,f,null,false)));
                break;
            case ControlDService s:
                bool on=s.Do!=null&&s.Status!=0;
                Add("Block",$"Block {s.Name} for the profile",on&&s.Do==0,()=>RunControlDPolicy(s.Name,()=>ControlDPolicyChanges.Service(profile,s,0,1)));
                Add("Bypass",$"Let {s.Name} through, past the profile's filters",on&&s.Do==1,()=>RunControlDPolicy(s.Name,()=>ControlDPolicyChanges.Service(profile,s,1,1)));
                if(s.Do is 2 or 3)Add(ControlDPolicyChanges.ServiceState(s with{Status=1}),$"{s.Name}'s redirect, kept as set in Control D",on,()=>RunControlDPolicy(s.Name,()=>ControlDPolicyChanges.Service(profile,s,s.Do.Value,1)));
                Add("Off",$"No rule for {s.Name}: the profile's filters decide",!on,()=>RunControlDPolicy(s.Name,()=>ControlDPolicyChanges.Service(profile,s,s.Do??0,0)));
                break;
            case ControlDOption o:
                Add(o.Type=="toggle"?"On":"On: "+(o.Value is {Length:>0}?o.Value:o.Default),$"Turn {o.Title} on",o.On,()=>RunControlDPolicy(o.Title,()=>ControlDPolicyChanges.Option(profile,o,true,null)));
                Add("Off",$"Turn {o.Title} off",!o.On,()=>RunControlDPolicy(o.Title,()=>ControlDPolicyChanges.Option(profile,o,false,null)));
                break;
            case ControlDRule r:
                if(r.Do is 2 or 3){items.Add(new MenuItem{Header="This rule spoofs or redirects; change it in Control D",IsEnabled=false});break;}
                Add("Block",$"Block {r.Host}",r.Status!=0&&r.Do==0,()=>ChangeControlDRuleAsync(policy.Endpoint,r.Host,"block"));
                Add("Allow",$"Allow (bypass) {r.Host}",r.Status!=0&&r.Do==1,()=>ChangeControlDRuleAsync(policy.Endpoint,r.Host,"allow"));
                Add("Off",$"Keep the rule for {r.Host}, switched off",r.Status==0,()=>ChangeControlDRuleAsync(policy.Endpoint,r.Host,"off"));
                Add("Edit rule…","Review the rule: block or allow, on or off, folder and comment",false,()=>ChangeControlDRuleAsync(policy.Endpoint,r.Host,"edit"));
                Add("Remove rule",$"Remove the rule for {r.Host} from the profile",false,()=>ChangeControlDRuleAsync(policy.Endpoint,r.Host,"remove"));
                break;
        }
        return items.ToArray();
    }

    async Task RunControlDPolicy(string name,Func<Task<ControlDChanges.Outcome>> change)
    {
        controldChangeResult=("Changing at Control D…","Muted",$"{name}: reading it again, changing it and reading it back");ShowControlDPolicy();
        ControlDChanges.Outcome outcome;
        try{outcome=await change();}
        catch(ControlDException error){outcome=new("Not applied",error.Message,null);}
        controldChangeResult=(outcome.State,outcome.Tone,$"{name}: {outcome.Detail}");
        ShowControlDPolicy();
        if(outcome.State is "Confirmed" or "Not confirmed" or "Not applied")LoadControlDPolicy();
    }

    Task ChangeControlDValueAsync(ControlDPolicyRow row)
    {
        if(row.Item is not ControlDOption o||controldPolicy is not {} policy||ControlDChanges.WriteNeeded())return Task.CompletedTask;
        string value=(row.Value??"").Trim();
        if(value.Length==0)return Task.CompletedTask;
        return RunControlDPolicy(o.Title,()=>ControlDPolicyChanges.Option(policy.Profile,o,true,value));
    }
}

// CTRLD-06: the Control D toolbar. The search (Grid.Column 0) and the right group (Grid.Column 2) keep their own
// widths at the edges; the pills (Grid.Column 1) are centred in the room between them. The room comes from the
// width the toolbar is arranged at, and the toolbar never asks for the pills' full width, so an ancestor that
// measures without a width limit cannot widen it past the panel's edge.
sealed class ControlDToolbarPanel:Panel
{
    internal double Room{get;private set;}
    UIElement Cell(int column)=>InternalChildren.Cast<UIElement>().FirstOrDefault(c=>Grid.GetColumn(c)==column);
    protected override Size MeasureOverride(Size available)
    {
        UIElement left=Cell(0),middle=Cell(1),right=Cell(2);
        var free=new Size(double.PositiveInfinity,available.Height);
        left?.Measure(free);right?.Measure(free);
        double sides=(left?.DesiredSize.Width??0)+(right?.DesiredSize.Width??0);
        double room=double.IsInfinity(available.Width)?double.PositiveInfinity:Math.Max(0,available.Width-sides);
        middle?.Measure(new Size(room,available.Height));
        double height=InternalChildren.Cast<UIElement>().Select(c=>c.DesiredSize.Height).DefaultIfEmpty(0).Max();
        return new Size(double.IsInfinity(room)?sides:sides+Math.Min(room,middle?.DesiredSize.Width??0),height);
    }
    protected override Size ArrangeOverride(Size final)
    {
        UIElement left=Cell(0),middle=Cell(1),right=Cell(2);
        double leftWidth=left?.DesiredSize.Width??0,rightWidth=right?.DesiredSize.Width??0;
        left?.Arrange(new Rect(0,0,leftWidth,final.Height));
        right?.Arrange(new Rect(Math.Max(leftWidth,final.Width-rightWidth),0,rightWidth,final.Height));
        Room=Math.Max(0,final.Width-leftWidth-rightWidth);
        if(middle!=null)
        {
            middle.Measure(new Size(Room,final.Height));
            double width=Math.Min(Room,middle.DesiredSize.Width);
            middle.Arrange(new Rect(leftWidth+(Room-width)/2,0,width,final.Height));
        }
        return final;
    }
}
