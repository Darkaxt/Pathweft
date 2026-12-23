using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Typography = System.Windows.Documents.Typography;

namespace FileExplorer;

// NET-19, NET-37: Protect, GlassWire's per-app firewall table in Pathweft's palette and fonts.
// Every app the service knows, with In and Out Connections pills (Allowed or Blocked; a click
// toggles; Blocked also when Windows Firewall's default blocks the program and no rule allows it),
// version, first and last seen, hosts over the last 24 hours, current rates and a traffic bar, most
// hosts first; a new program to review is marked in First Seen, and each row's menu mutes or snoozes
// its notices (NET-42; the digest card is gone). A block is a Windows Firewall rule the network service creates for
// the app's program path; Pathweft sends protect_set from these controls and protect_enable from these controls
// or the Quick controls Firewall Protect tile. It also sends protect_set from MCP set_firewall_block after Apply in its review window
// (MCP-11), never from the command line. Rules kept from a GlassWire
// migration and folder blocks (NetworkMigration.cs) count as Pathweft's own.
internal sealed partial class PerformancePanel
{
    readonly Grid protectPage=new(){Margin=new(0,10,0,0)};
    readonly Button protectSwitch=new();
    readonly ComboBox protectFilter=new(){MinWidth=110};
    readonly TextBox protectSearch=new(){MinWidth=200};
    readonly ListView protectList=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent};
    readonly TextBlock protectStatus=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,0)};
    readonly Button protectRulesButton=new(),protectStaleButton=new(),protectFilterButton=new();
    // NET-50: an app's hosts (its "+N more" button), the status summary moved to the switch's tooltip.
    readonly Popup protectHostsPopup=new(){StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Bottom,PopupAnimation=PopupAnimation.Fade};
    readonly StackPanel protectHostRows=new();
    string protectSummary="";Task protectHostsLoad=Task.CompletedTask;
    readonly Border protectReport=new(){Visibility=Visibility.Collapsed,Padding=new(12,8,12,8),Margin=new(0,8,0,4),CornerRadius=new(6),BorderThickness=new(1)};
    readonly TextBlock protectReportError=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,6),Visibility=Visibility.Collapsed};
    readonly UniformGrid protectReportTiles=new(){Rows=1,Margin=new(0,0,-6,0)};
    readonly TextBlock protectOwnersCaption=new(){Text="Rules by owner",FontSize=11,Margin=new(0,10,0,4)};
    readonly Grid protectOwnerBar=new(){Height=8,Margin=new(0,0,0,6)};
    readonly WrapPanel protectOwnerLegend=new();
    readonly Grid protectChecks=new(){Margin=new(0,2,0,0)};
    FirewallReport protectReportData;Button protectReportRemove;
    FirewallState protectFirewall=new();
    (long App,string Dir)[] protectStale=[];
    ProtectRow[] protectRows=[];
    bool protectOn=true,protectBusy,protectLoaded;
    CancellationTokenSource protectCancel;Task protectLoad=Task.CompletedTask,protectChange=Task.CompletedTask;
    internal static readonly string[] ProtectNeverBlock={"svchost.exe","lsass.exe","services.exe","tailscaled.exe","tailscale-ipn.exe","pathweft-netd.exe","pathweft.exe"};
    // #50 item 9 (NET-72): Protect's status is the Maintenance status bar: the app as a chip, the result as a pill, the explanation as the note.
    MaintenanceStatusBar protectBar;MaintenanceStatusBar.Summary? protectSaid;
    static MaintenanceStatusBar.Pill Said(string text,string tone)=>new(text,tone);
    void ProtectSay(string text,string note,params MaintenanceStatusBar.Pill[] pills){var summary=new MaintenanceStatusBar.Summary(text,pills,note);protectSaid=summary;protectBar.Show(summary);}
#if DEBUG
    internal Grid ProtectPageForVerification=>protectPage;
    internal Task ProtectLoadForVerification=>protectLoad;
    internal ProtectRow[] ProtectRowsForVerification=>protectRows;
    internal ProtectRow[] ProtectShownForVerification=>(protectList.ItemsSource as ListCollectionView)?.SourceCollection as ProtectRow[]??[];
    internal string ProtectStatusForVerification=>protectStatus.Text+" "+protectSummary;
    internal string ProtectStatusLineForVerification=>protectStatus.Text;
    internal MaintenanceStatusBar.Shown ProtectStatusBarForVerification=>protectBar.ForVerification();
    internal string ProtectSwitchTipForVerification=>protectSwitch.ToolTip as string;
    internal bool ProtectSwitchInsideForVerification=>protectSwitch.Content is Border track&&track.Child is Grid g&&g.Children.OfType<TextBlock>().Any(t=>t.Text is "ON" or "OFF");
    internal bool ProtectShowComboShownForVerification=>protectFilter.Parent!=null;
    internal string[] ProtectRulesMenuForVerification=>ProtectRulesMenu().Items.OfType<MenuItem>().Select(i=>i.Header as string).ToArray();
    internal string[] ProtectGroupsForVerification=>(protectList.ItemsSource as ListCollectionView)?.Groups?.OfType<CollectionViewGroup>().Select(g=>g.Name as string).ToArray()??[];
    internal Popup ProtectHostsPopupForVerification=>protectHostsPopup;
    internal double ProtectColumnsWidthForVerification=>((GridView)protectList.View).Columns.Sum(c=>c.Width);
    internal double ProtectListWidthForVerification=>protectList.ActualWidth;
    internal string[] ProtectHostRowsForVerification=>protectHostRows.Children.OfType<FrameworkElement>().Select(AutomationProperties.GetName).ToArray();
    internal Task ProtectShowHostsForVerification(ProtectRow row){ShowAppHosts(row,protectList);return protectHostsLoad;}
    internal bool ProtectOnForVerification=>protectOn;
    internal void ProtectFilterForVerification(int index)=>protectFilter.SelectedIndex=index;
    internal Task ProtectToggleForVerification(ProtectRow row,string dir){ToggleProtect(row,dir);return protectChange;}
    internal Task ProtectSwitchForVerification(){SwitchProtect();return protectChange;}
    // NET-74: the pill's menu (headers, checked, enabled) and choosing one of its items.
    internal (string Header,bool Checked,bool Enabled)[] ProtectPillMenuForVerification(ProtectRow row,string dir)=>PillMenu(row,dir).Items.OfType<MenuItem>().Select(i=>(i.Header as string,i.IsChecked,i.IsEnabled)).ToArray();
    internal Task ProtectPillChooseForVerification(ProtectRow row,string dir,string header)
    {
        var before=protectChange;var item=PillMenu(row,dir).Items.OfType<MenuItem>().First(i=>i.Header as string==header);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));return protectChange!=before?protectChange:Task.CompletedTask;
    }
    internal bool ProtectModeListShownForVerification=>ProtectFind<ComboBox>(protectPage).Any(c=>AutomationProperties.GetName(c)=="Firewall mode");
    static IEnumerable<T> ProtectFind<T>(DependencyObject node) where T:DependencyObject
    {
        foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()){if(child is T t)yield return t;foreach(var x in ProtectFind<T>(child))yield return x;}
    }
    // #46 item 5: what the Rules report shows: its tiles, owner legend and checks, by their accessible names.
    internal string ProtectReportForVerification=>string.Join(" | ",protectReportTiles.Children.Cast<FrameworkElement>().Concat(protectOwnerLegend.Children.Cast<FrameworkElement>()).Concat(protectChecks.Children.Cast<FrameworkElement>()).Select(AutomationProperties.GetName));
    internal (string Name,Brush Badge)[] ProtectReportChecksForVerification=>protectChecks.Children.OfType<DockPanel>().Select(r=>(AutomationProperties.GetName(r),((Border)r.Children[0]).BorderBrush)).ToArray();
    internal Brush[] ProtectReportTileBrushesForVerification=>protectReportTiles.Children.OfType<Border>().Select(t=>((TextBlock)((StackPanel)t.Child).Children[0]).Foreground).ToArray();
    internal int ProtectReportOwnerSegmentsForVerification=>protectOwnerBar.Children.Count;
    internal double[] ProtectReportOwnerShadesForVerification=>protectOwnerBar.Children.OfType<Border>().Select(b=>b.Opacity).ToArray();
    internal bool ProtectReportRemoveShownForVerification=>protectReportRemove?.Parent is Panel p&&protectChecks.Children.OfType<DockPanel>().Any(r=>r.Children.Contains(p));
    internal bool ProtectReportShownForVerification{get=>protectReport.Visibility==Visibility.Visible;set=>protectReport.Visibility=value?Visibility.Visible:Visibility.Collapsed;}
    internal int ProtectStaleForVerification=>protectStale.Length;
    internal Task ProtectRemoveStaleForVerification(){RemoveStale();return protectChange;}
    internal MenuItem[] ProtectMenuForVerification(ProtectRow row)=>ProtectMenu(row);
    internal Task ProtectReloadForVerification(){LoadProtect();return protectLoad;}
    // NET-59: whether the review mark shows in the Apps cell and in the First Seen cell of a row.
    internal async Task<(bool Apps,bool FirstSeen)> ProtectReviewMarkForVerification(ProtectRow row)
    {
        var columns=((GridView)protectList.View).Columns;
        static bool Find(DependencyObject node)
        {
            if(node is TextBlock{Text:"\uE7BA"} mark&&mark.Visibility==Visibility.Visible)return true;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)if(Find(VisualTreeHelper.GetChild(node,i)))return true;
            return false;
        }
        // A template loaded outside the list attaches its bindings later on the dispatcher: let them run before reading.
        async Task<bool> Marked(string header){var root=(FrameworkElement)columns.First(c=>c.Header as string==header).CellTemplate.LoadContent();root.DataContext=row;await Dispatcher.Yield(DispatcherPriority.Background);return Find(root);}
        return (await Marked("Apps"),await Marked("First Seen"));
    }
    internal string[] ProtectHeadersForVerification=>((GridView)protectList.View).Columns.Select(c=>c.Header as string).ToArray();
#endif

    void BuildProtect()
    {
        protectPage.RowDefinitions.Add(new(){Height=GridLength.Auto});protectPage.RowDefinitions.Add(new(){Height=GridLength.Auto});protectPage.RowDefinitions.Add(new(){Height=GridLength.Auto});protectPage.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        // NET-37: GlassWire's Protect bar: captioned groups (Firewall with its switch and
        // Search; NET-74: no one-entry Firewall Mode list), the filter, then Rules and the other actions at the right. The last child is a
        // fill spacer: the migration buttons insert before it (NetworkMigration.cs).
        var bar=new DockPanel{LastChildFill=true};protectPage.Children.Add(bar);
        // NET-50: GlassWire's captions (larger, light) and a thin divider between the groups.
        bool firstGroup=true;
        FrameworkElement Captioned(string caption,FrameworkElement control)
        {
            if(!firstGroup){var divider=new Border{Width=1,Margin=new(0,2,20,6)};divider.SetResourceReference(Border.BackgroundProperty,"CardBorder");DockPanel.SetDock(divider,Dock.Left);bar.Children.Add(divider);}
            firstGroup=false;
            var group=new StackPanel{Margin=new(0,0,20,6),VerticalAlignment=VerticalAlignment.Bottom};
            var text=new TextBlock{Text=caption,FontSize=13,Margin=new(0,0,0,6)};text.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
            group.Children.Add(text);control.Margin=new Thickness(0);group.Children.Add(control);
            DockPanel.SetDock(group,Dock.Left);bar.Children.Add(group);return group;
        }
        protectSwitch.SetResourceReference(StyleProperty,"Ghost");protectSwitch.Padding=new Thickness(0);protectSwitch.MinHeight=32;
        protectSwitch.HorizontalAlignment=HorizontalAlignment.Left;protectSwitch.Click+=(_,_)=>SwitchProtect();ShowProtectSwitch();
        Captioned("Firewall",protectSwitch);
        protectSearch.SetResourceReference(StyleProperty,"PerformanceFilter");protectSearch.Tag="Search apps";protectSearch.MinHeight=32;
        AutomationProperties.SetName(protectSearch,"Search Protect apps");protectSearch.TextChanged+=(_,_)=>ShowProtect();
        Captioned("Search",protectSearch);
        protectFilter.ItemsSource=new[]{"All apps","Active apps","Blocked apps","New apps"};protectFilter.SelectedIndex=1;protectFilter.MinHeight=32;
        protectFilter.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(protectFilter,"Filter apps");protectFilter.ToolTip="Active apps: traffic in the last 24 hours. New apps: first seen in the last 7 days.";
        protectFilter.SelectionChanged+=(_,_)=>ShowProtect();
        // NET-50: GlassWire's Filter button beside Search (the Show list was not GlassWire's); its menu picks the apps shown.
        NetworkToggle(protectFilterButton,"Filter","Filter the apps: all, active in the last 24 hours, blocked or new","\uE71C");
        protectFilterButton.Margin=new Thickness(8,0,0,6);protectFilterButton.VerticalAlignment=VerticalAlignment.Bottom;
        protectFilterButton.Click+=(_,_)=>
        {
            var menu=new ContextMenu{PlacementTarget=protectFilterButton,Placement=PlacementMode.Bottom};
            for(int i=0;i<4;i++){int index=i;var item=new MenuItem{Header=((string[])protectFilter.ItemsSource)[i],IsCheckable=true,IsChecked=protectFilter.SelectedIndex==i};item.Click+=(_,_)=>protectFilter.SelectedIndex=index;menu.Items.Add(item);}
            menu.IsOpen=true;
        };
        DockPanel.SetDock(protectFilterButton,Dock.Left);bar.Children.Add(protectFilterButton);
        // NET-50: Pathweft's own rule tools (the report, folder blocks, GlassWire's rules, stale rules) in one Rules menu at the right.
        NetworkToggle(protectRulesButton,"Rules","Windows Firewall rules: the report, folder blocks and GlassWire's rules","\ue9d9");protectRulesButton.Margin=new Thickness(0,0,0,6);protectRulesButton.VerticalAlignment=VerticalAlignment.Bottom;
        protectRulesButton.Click+=(_,_)=>{var menu=ProtectRulesMenu();menu.PlacementTarget=protectRulesButton;menu.Placement=PlacementMode.Bottom;menu.IsOpen=true;};
        DockPanel.SetDock(protectRulesButton,Dock.Right);bar.Children.Add(protectRulesButton);
        protectStaleButton.Visibility=Visibility.Collapsed;protectStaleButton.Click+=(_,_)=>RemoveStale();
        bar.Children.Add(new Border());
        var cards=new StackPanel();Grid.SetRow(cards,2);protectPage.Children.Add(cards);
        BuildMigration(bar,cards);
        // NET-50: the line shows only results and warnings; the summary is the Firewall switch's tooltip.
        var hideEmpty=new Style(typeof(TextBlock));var empty=new Trigger{Property=TextBlock.TextProperty,Value=""};empty.Setters.Add(new Setter(VisibilityProperty,Visibility.Collapsed));hideEmpty.Triggers.Add(empty);
        protectStatus.Style=hideEmpty;
        protectStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        protectBar=new(protectStatus,(text,tone)=>PerformanceDetailBar.Chip(text,tone));Grid.SetRow(protectBar.Root,1);protectPage.Children.Add(protectBar.Root);
        BuildAppHostsPopup();
        protectReport.SetResourceReference(Border.BackgroundProperty,"CardBackground");protectReport.SetResourceReference(Border.BorderBrushProperty,"CardBorder");
        var reportStack=new StackPanel();BuildFirewallReport(reportStack);reportStack.Children.Add(protectFolders);
        var firewall=new Button{Content="Open Windows Defender Firewall",Margin=new Thickness(0,8,0,0),HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(10,4,10,4)};
        firewall.SetResourceReference(StyleProperty,"AuxiliaryAction");AutomationProperties.SetName(firewall,"Open Windows Defender Firewall with Advanced Security");
        firewall.Click+=(_,_)=>{try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mmc.exe","wf.msc"){UseShellExecute=true});}catch(System.ComponentModel.Win32Exception error){protectStatus.Text=error.Message;}};
        reportStack.Children.Add(firewall);protectReport.Child=reportStack;AutomationProperties.SetName(protectReport,"Windows Firewall rules report");
        cards.Children.Insert(0,protectReport);
        protectList.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(protectList,"Protect apps");
        VirtualizingPanel.SetIsVirtualizing(protectList,true);VirtualizingPanel.SetVirtualizationMode(protectList,VirtualizationMode.Recycling);ScrollViewer.SetCanContentScroll(protectList,true);
        var view=new GridView{AllowsColumnReorder=false};
        // NET-37: GlassWire's columns, in its order.
        view.Columns.Add(new GridViewColumn{Header="Apps",CellTemplate=ProtectAppCell(),Width=170});
        view.Columns.Add(new GridViewColumn{Header="In Connections",CellTemplate=PillCell("In"),Width=112});
        view.Columns.Add(new GridViewColumn{Header="Out Connections",CellTemplate=PillCell("Out"),Width=112});
        view.Columns.Add(new GridViewColumn{Header="Version",CellTemplate=VersionCell(),Width=64});
        // NET-42: the owner's "first/last/total seen": First Seen, Last Seen and the Traffic column.
        view.Columns.Add(new GridViewColumn{Header="First Seen",CellTemplate=FirstSeenCell(),Width=90});
        view.Columns.Add(new GridViewColumn{Header="Last Seen",CellTemplate=TextCell("LastSeenText"),Width=90});
        view.Columns.Add(new GridViewColumn{Header="Hosts",CellTemplate=HostsCell(),Width=180});
        view.Columns.Add(new GridViewColumn{Header="↓",DisplayMemberBinding=new Binding("DownRateText"),Width=58});
        view.Columns.Add(new GridViewColumn{Header="↑",DisplayMemberBinding=new Binding("UpRateText"),Width=58});
        view.Columns.Add(new GridViewColumn{Header="Traffic",CellTemplate=TrafficCell(),Width=110});
        protectList.View=view;
        // NET-50: every column in view as GlassWire's: Apps takes the width the others leave.
        protectList.SizeChanged+=(_,_)=>view.Columns[0].Width=Math.Max(150,protectList.ActualWidth-view.Columns.Skip(1).Sum(c=>c.Width)-28);
        // NET-50: GlassWire's "Active Apps" group header, collapsible.
        VirtualizingPanel.SetIsVirtualizingWhenGrouping(protectList,true);protectList.GroupStyle.Add(new GroupStyle{ContainerStyle=ProtectGroupStyle()});Grid.SetRow(protectList,3);protectPage.Children.Add(protectList);
        SetupProtectDetails();
        // NET-42: each row's notices: snooze for 7 days, mute or unmute.
        protectList.ContextMenu=new ContextMenu();
        protectList.ContextMenuOpening+=(_,e)=>
        {
            var item=ItemsControl.ContainerFromElement(protectList,e.OriginalSource as DependencyObject) as ListViewItem;
            if(item?.DataContext is not ProtectRow row){e.Handled=true;return;}
            protectList.ContextMenu.Items.Clear();
            foreach(var menuItem in ProtectMenu(row))protectList.ContextMenu.Items.Add(menuItem);
        };
    }

    MenuItem[] ProtectMenu(ProtectRow row)
    {
        var state=networkDigestState??=NetworkDigestState.Load();
        string target=row.Target;var now=DateTimeOffset.UtcNow;
        bool muted=state.Muted.Contains(target),snoozed=!muted&&state.Snoozed.TryGetValue(target,out var until)&&until>now.ToUnixTimeSeconds();
        var snooze=new MenuItem{Header=snoozed?"Notices snoozed until "+DateTimeOffset.FromUnixTimeSeconds(state.Snoozed[target]).ToLocalTime().ToString("d"):"Snooze notices for 7 days",IsEnabled=!muted&&!snoozed};
        snooze.Click+=(_,_)=>SnoozeNetwork(target);
        var mute=new MenuItem{Header=muted?"Unmute notices":"Mute notices"};
        mute.Click+=(_,_)=>SetNetworkMute(target,!muted);
        return [snooze,mute];
    }

    // NET-59: the app's icon and name, with the mark of a new program to review (NET-42) at the end of
    // the row's header; its tooltip gives the reason.
    static DataTemplate ProtectAppCell()
    {
        var body=new FrameworkElementFactory(typeof(DockPanel));
        var icon=new FrameworkElementFactory(typeof(Image));icon.SetValue(FrameworkElement.WidthProperty,16d);icon.SetValue(FrameworkElement.HeightProperty,16d);icon.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,6,0));
        icon.SetBinding(Image.SourceProperty,new Binding("Icon"));icon.SetValue(DockPanel.DockProperty,Dock.Left);body.AppendChild(icon);
        var mark=new FrameworkElementFactory(typeof(TextBlock));mark.SetValue(TextBlock.TextProperty,"\uE7BA");mark.SetValue(TextBlock.FontFamilyProperty,new FontFamily("Segoe Fluent Icons"));
        mark.SetValue(TextBlock.FontSizeProperty,12d);mark.SetValue(FrameworkElement.MarginProperty,new Thickness(6,0,0,0));mark.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);mark.SetValue(DockPanel.DockProperty,Dock.Right);
        mark.SetResourceReference(TextBlock.ForegroundProperty,"RiskHigh");mark.SetBinding(UIElement.VisibilityProperty,new Binding("ReviewVisibility"));
        mark.SetBinding(FrameworkElement.ToolTipProperty,new Binding("ReviewTip"));mark.SetBinding(AutomationProperties.NameProperty,new Binding("ReviewTip"));body.AppendChild(mark);
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("Name"));text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        text.SetBinding(FrameworkElement.ToolTipProperty,new Binding("Name"));body.AppendChild(text);
        return new DataTemplate{VisualTree=body};
    }

    // NET-42: the first-seen date.
    static DataTemplate FirstSeenCell()
    {
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("FirstSeenText"));
        text.SetBinding(FrameworkElement.ToolTipProperty,new Binding("FirstSeenTip"));
        text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        return new DataTemplate{VisualTree=text};
    }

    static DataTemplate TextCell(string property)
    {
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding(property));text.SetBinding(FrameworkElement.ToolTipProperty,new Binding(property));
        text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        return new DataTemplate{VisualTree=text};
    }

    // The version, with the publisher as its tooltip.
    static DataTemplate VersionCell()
    {
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("VersionText"));text.SetBinding(FrameworkElement.ToolTipProperty,new Binding("PublisherText"));
        text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        return new DataTemplate{VisualTree=text};
    }

    // NET-37: the Firewall switch, a sliding track with ON or OFF beside it.
    void ShowProtectSwitch()
    {
        // NET-50: GlassWire's switch: ON or OFF inside the track, the knob at the other end (right when on, like the other switches).
        var track=new Border{Width=64,Height=26,CornerRadius=new CornerRadius(13),BorderThickness=new Thickness(1),VerticalAlignment=VerticalAlignment.Center,UseLayoutRounding=true};
        var inside=new Grid();
        var knob=new System.Windows.Shapes.Ellipse{Width=18,Height=18,Margin=new Thickness(3,0,3,0),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=protectOn?HorizontalAlignment.Right:HorizontalAlignment.Left};
        var label=new TextBlock{Text=protectOn?"ON":"OFF",FontSize=11,FontWeight=FontWeights.SemiBold,Margin=protectOn?new Thickness(11,0,0,0):new Thickness(0,0,9,0),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=protectOn?HorizontalAlignment.Left:HorizontalAlignment.Right};
        if(protectOn){track.SetResourceReference(Border.BackgroundProperty,"NetworkAllowed");track.SetResourceReference(Border.BorderBrushProperty,"NetworkAllowed");var ink=SystemParameters.HighContrast?SystemColors.WindowBrush:Brushes.White;knob.Fill=ink;label.Foreground=ink;}
        else{track.Background=Brushes.Transparent;track.SetResourceReference(Border.BorderBrushProperty,"Muted");knob.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Muted");label.SetResourceReference(TextBlock.ForegroundProperty,"Muted");}
        inside.Children.Add(label);inside.Children.Add(knob);track.Child=inside;
        protectSwitch.Content=track;protectSwitch.Tag=protectOn?"on":null;
        string name=protectOn?"Turn Pathweft Protect off":"Turn Pathweft Protect on";AutomationProperties.SetName(protectSwitch,name);
        protectSwitch.ToolTip=name+" (all of Pathweft's block rules, without forgetting them)"+(protectSummary.Length>0?"\n"+protectSummary:"");
    }

    // NET-50: GlassWire's Traffic column is a time chart: the app's download (Accent) and upload
    // (TransferWarn) stacked per half hour over the last 24 hours; the total is in the tooltip.
    static DataTemplate TrafficCell()
    {
        var chart=new FrameworkElementFactory(typeof(ProtectSparkline));chart.SetValue(FrameworkElement.WidthProperty,100d);chart.SetValue(FrameworkElement.HeightProperty,22d);
        chart.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);
        chart.SetBinding(ProtectSparkline.RowProperty,new Binding());chart.SetBinding(FrameworkElement.ToolTipProperty,new Binding("TrafficTip"));chart.SetBinding(AutomationProperties.NameProperty,new Binding("TrafficTip"));
        return new DataTemplate{VisualTree=chart};
    }

    // NET-37 and CTRLD-09: the pill's style: tinted by Tag, "blocked" red, "redirected" accent, "failed" muted,
    // otherwise green (Allowed), with the chevron of its menu.
    internal static Style PillStyle(bool shielded)
    {
        var template=new ControlTemplate(typeof(Button));
        var root=new FrameworkElementFactory(typeof(Grid));
        var tint=new FrameworkElementFactory(typeof(Border));tint.SetValue(Border.CornerRadiusProperty,new CornerRadius(3));tint.SetValue(UIElement.OpacityProperty,.28);
        tint.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BorderBrushProperty));root.AppendChild(tint);
        var edge=new FrameworkElementFactory(typeof(Border));edge.SetValue(Border.CornerRadiusProperty,new CornerRadius(3));edge.SetValue(Border.BorderThicknessProperty,new TemplateBindingExtension(Control.BorderThicknessProperty));
        edge.SetValue(Border.BorderBrushProperty,new TemplateBindingExtension(Control.BorderBrushProperty));edge.SetValue(Border.PaddingProperty,new Thickness(10,3,8,4));
        var line=new FrameworkElementFactory(typeof(DockPanel));
        var chevron=new FrameworkElementFactory(typeof(TextBlock),"chevron");chevron.SetValue(TextBlock.TextProperty,"");chevron.SetValue(TextBlock.FontFamilyProperty,new FontFamily("Segoe Fluent Icons"));
        chevron.SetValue(TextBlock.FontSizeProperty,9d);chevron.SetValue(FrameworkElement.MarginProperty,new Thickness(8,0,0,0));chevron.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        chevron.SetValue(DockPanel.DockProperty,Dock.Right);line.AppendChild(chevron);
        var content=new FrameworkElementFactory(typeof(ContentPresenter));content.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);line.AppendChild(content);
        edge.AppendChild(line);root.AppendChild(edge);template.VisualTree=root;
        var disabled=new Trigger{Property=UIElement.IsEnabledProperty,Value=false};disabled.Setters.Add(new Setter(UIElement.OpacityProperty,.45));template.Triggers.Add(disabled);
        // NET-50: an app Pathweft cannot block shows its state with GlassWire's shield instead of the chevron.
        if(shielded)
        {
            var shield=new DataTrigger{Binding=new Binding("Fixed"),Value=true};shield.Setters.Add(new Setter(TextBlock.TextProperty,"\uEA18","chevron"));shield.Setters.Add(new Setter(TextBlock.FontSizeProperty,11d,"chevron"));
            shield.Setters.Add(new Setter(FrameworkElement.CursorProperty,System.Windows.Input.Cursors.Arrow));template.Triggers.Add(shield);
        }
        var focus=new Trigger{Property=UIElement.IsKeyboardFocusedProperty,Value=true};focus.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(2)));template.Triggers.Add(focus);
        var style=new Style(typeof(Button));
        style.Setters.Add(new Setter(Control.TemplateProperty,template));style.Setters.Add(new Setter(Control.FontSizeProperty,12d));style.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.CursorProperty,System.Windows.Input.Cursors.Hand));style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty,100d));
        style.Setters.Add(new Setter(Control.BorderBrushProperty,new DynamicResourceExtension("NetworkAllowed")));style.Setters.Add(new Setter(Control.ForegroundProperty,new DynamicResourceExtension("Palette.E8EEF6")));
        var blocked=new Trigger{Property=FrameworkElement.TagProperty,Value="blocked"};
        blocked.Setters.Add(new Setter(Control.BorderBrushProperty,new DynamicResourceExtension("RiskHigh")));
        style.Triggers.Add(blocked);
        foreach(var (tag,brush) in new[]{("redirected","Accent"),("failed","Muted")})
        {
            var other=new Trigger{Property=FrameworkElement.TagProperty,Value=tag};other.Setters.Add(new Setter(Control.BorderBrushProperty,new DynamicResourceExtension(brush)));style.Triggers.Add(other);
        }
        return style;
    }

    // NET-37: GlassWire's In or Out pill in Pathweft's palette: a filled rectangle tinted Allowed
    // (green) or Blocked (red), light text and a chevron; NET-74: a click opens its Allow / Block menu.
    DataTemplate PillCell(string dir)
    {
        var style=PillStyle(true);
        var button=new FrameworkElementFactory(typeof(Button));
        button.SetValue(StyleProperty,style);button.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);
        button.SetBinding(ContentControl.ContentProperty,new Binding(dir+"Text"));button.SetBinding(FrameworkElement.TagProperty,new Binding(dir+"State"));
        button.SetBinding(FrameworkElement.ToolTipProperty,new Binding(dir+"Tip"));button.SetBinding(AutomationProperties.NameProperty,new Binding(dir+"Name"));
        button.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler((sender,_)=>
        {
            if(sender is not FrameworkElement pill||pill.DataContext is not ProtectRow row)return;
            var menu=PillMenu(row,dir.ToLowerInvariant());menu.PlacementTarget=pill;menu.Placement=PlacementMode.Bottom;menu.IsOpen=true;
        }));
        return new DataTemplate{VisualTree=button};
    }

    void LoadProtect()
    {
        // NET-35: the Protect widget shows without the Network view, so Protect loads in Network mode.
        if(disposed||!networkOnly)return;
        protectCancel?.Cancel();var cancel=protectCancel=new CancellationTokenSource();
        protectLoad=LoadProtectAsync(cancel.Token);
    }

    async Task LoadProtectAsync(CancellationToken token)
    {
        try
        {
            var end=DateTimeOffset.UtcNow;long t=end.ToUnixTimeSeconds(),f=t-86_400;
            protectStatus.Text="";
            var apps=await ProtectReader.RequestAsync("apps",null,token);
            if(token.IsCancellationRequested)return;
            if(apps==null){protectRows=[];protectLoaded=false;ShowProtect();RefreshProtectCard();protectStatus.Text=(ProtectReader.LastError??"The network monitor service is not running.")+" Protect needs the Pathweft network monitor service installed with Pathweft.";return;}
            var rules=await ProtectReader.RequestAsync("protect_list",null,token);
            var usage=await ProtectReader.RequestAsync("usage",new{start=f,end=t},token);
            JsonElement? hosts=null;
            try{hosts=await ProtectReader.RequestAsync("app_hosts",new{start=f,end=t},token);}catch(InvalidOperationException){}
            // NET-50: the Traffic column's 24-hour charts, 48 half hours per app (from 1.1.156's service).
            JsonElement? series=null;long step=1800,first=(f/step)*step;
            try{series=await ProtectReader.RequestAsync("app_series",new{start=first,end=t,step},token);}catch(InvalidOperationException){}
            var points=new Dictionary<long,(long In,long Out)[]>();
            if(series is {} sr&&sr.TryGetProperty("apps",out var sa)&&sa.ValueKind==JsonValueKind.Array)
                foreach(var x in sa.EnumerateArray())
                {
                    var buckets=new (long In,long Out)[(int)((t-first)/step)+1];
                    if(x.TryGetProperty("points",out var pts)&&pts.ValueKind==JsonValueKind.Array)
                        foreach(var pt in pts.EnumerateArray()){long i=(pt[0].GetInt64()-first)/step;if(i>=0&&i<buckets.Length)buckets[i]=(buckets[i].In+pt[1].GetInt64(),buckets[i].Out+pt[2].GetInt64());}
                    points[NetworkTraffic.Long(x,"app")]=buckets;
                }
            var firewall=await Task.Run(()=>FirewallState.Source(),token);
            if(token.IsCancellationRequested)return;
            protectFirewall=firewall;
            protectOn=rules is {} r&&r.TryGetProperty("on",out var on)?on.ValueKind!=JsonValueKind.False:true;
            // NET-57: the rows (icons, countries and every firewall rule checked per program) are built off the UI thread.
            bool isOn=protectOn;var live=networkLive.ToDictionary(x=>x.App);
            var (rows,stale,report)=await PaneView.RunSta(()=>
            {
            var ruleList=rules is {} rl&&rl.TryGetProperty("rules",out var rr)&&rr.ValueKind==JsonValueKind.Array
                ?rr.EnumerateArray().Select(x=>(App:NetworkTraffic.Long(x,"app"),Dir:x.GetProperty("dir").GetString(),Path:x.TryGetProperty("path",out var p)?p.GetString():"",Present:x.TryGetProperty("present",out var pr)&&pr.ValueKind==JsonValueKind.True)).ToArray()
                :[];
            var extra=rules is {} el&&el.TryGetProperty("extra",out var ee)&&ee.ValueKind==JsonValueKind.Array
                ?ee.EnumerateArray().Select(x=>(Path:x.GetProperty("path").GetString(),Dir:x.GetProperty("dir").GetString(),Rule:new ProtectExtra(x.GetProperty("rule").GetString(),x.GetProperty("origin").GetString(),x.GetProperty("action").GetString(),(int)NetworkTraffic.Long(x,"profiles")))).ToArray()
                :[];
            var traffic=usage is {} u?NetworkAppRow.ParseUsage(u).ToDictionary(x=>x.App):new();
            var hostInfo=new Dictionary<long,(long Hosts,string Top,string TopIp)>();
            if(hosts is {} h&&h.TryGetProperty("apps",out var ha)&&ha.ValueKind==JsonValueKind.Array)
                foreach(var x in ha.EnumerateArray())hostInfo[NetworkTraffic.Long(x,"app")]=(NetworkTraffic.Long(x,"hosts"),x.TryGetProperty("top",out var top)?top.GetString():"",x.TryGetProperty("top_ip",out var ti)&&ti.ValueKind==JsonValueKind.String?ti.GetString():null);
            var identities=apps.Value.TryGetProperty("apps",out var list)&&list.ValueKind==JsonValueKind.Array?list.EnumerateArray().ToArray():[];
            string Text(JsonElement a,string name)=>a.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
            // One row per program path (identities of one path over time), else per identity.
            var built=identities.Where(a=>Text(a,"kind")!="tunnel").GroupBy(a=>Text(a,"path")?.ToLowerInvariant()??"id:"+NetworkTraffic.Long(a,"id")).Select(g=>
            {
                var ids=g.Select(a=>NetworkTraffic.Long(a,"id")).ToArray();var newest=g.OrderByDescending(a=>NetworkTraffic.Long(a,"id")).First();
                string path=Text(newest,"path"),kind=Text(newest,"kind")??"";
                long down=ids.Sum(i=>traffic.TryGetValue(i,out var x)?x.In:0),up=ids.Sum(i=>traffic.TryGetValue(i,out var x)?x.Out:0);
                double downRate=ids.Sum(i=>live.TryGetValue(i,out var x)?x.InRate:0),upRate=ids.Sum(i=>live.TryGetValue(i,out var x)?x.OutRate:0);
                var hostList=ids.Where(hostInfo.ContainsKey).Select(i=>hostInfo[i]).ToArray();
                string why=path==null?"It has no program path (a system component, service group or name-only identity), so a firewall rule cannot name it."
                    :kind!="app"?$"It is a {kind}, not an ordinary program."
                    :ProtectNeverBlock.Contains(System.IO.Path.GetFileName(path).ToLowerInvariant())?$"{System.IO.Path.GetFileName(path)} is never blocked: Windows, Tailscale or Pathweft depend on it.":null;
                var mine=ruleList.Where(x=>ids.Contains(x.App)||path!=null&&string.Equals(x.Path,path,StringComparison.OrdinalIgnoreCase)).ToArray();
                var kept=path==null?[]:extra.Where(x=>FirewallState.ProgramKey(x.Path)==FirewallState.ProgramKey(path)).ToArray();
                DateTimeOffset? Seen(string name,bool first)
                {
                    var times=g.Select(a=>DateTimeOffset.TryParse(Text(a,name),System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AssumeUniversal,out var x)?x:(DateTimeOffset?)null).Where(x=>x!=null).ToArray();
                    return times.Length==0?null:first?times.Min():times.Max();
                }
                return new ProtectRow
                {
                    Id=NetworkTraffic.Long(newest,"id"),Ids=ids,Name=Text(newest,"name")??"?",Path=path,Kind=kind,Icon=Thumbnails.AppIcon(path),
                    Target=(path??Text(newest,"key")??"").ToLowerInvariant(),FirstSeen=Seen("first_seen",true),LastSeen=Seen("last_seen",false),
                    Publisher=Text(newest,"publisher")??(newest.TryGetProperty("signed",out var s)&&s.ValueKind==JsonValueKind.True?"Signed":"Unsigned"),Version=Text(newest,"version"),
                    Down=down,Up=up,DownRate=downRate,UpRate=upRate,Hosts=hostList.Sum(x=>x.Hosts),TopHost=hostList.OrderByDescending(x=>x.Hosts).Select(x=>x.Top).FirstOrDefault(),
                    TopCountry=hostList.OrderByDescending(x=>x.Hosts).Select(x=>x.TopIp).FirstOrDefault() is {} topIp?NetworkGeo.Country(topIp):null,
                    Series=Merge(ids.Where(points.ContainsKey).Select(i=>points[i]).ToArray()),
                    Refusal=why,On=isOn,
                    InRules=mine.Where(x=>x.Dir=="in").Select(x=>(x.App,x.Present)).ToArray(),OutRules=mine.Where(x=>x.Dir=="out").Select(x=>(x.App,x.Present)).ToArray(),
                    InForeign=path==null?[]:firewall.ForeignBlocks(path,"in"),OutForeign=path==null?[]:firewall.ForeignBlocks(path,"out"),CurrentProfiles=firewall.CurrentProfiles,
                    InDefault=path!=null&&firewall.DefaultBlocks(path,"in"),OutDefault=path!=null&&firewall.DefaultBlocks(path,"out"),
                    FirewallNotice=firewall.EnforcementNotice,FirewallInactive=firewall.EnforcementInactive,PolicyOnly=firewall.GroupPolicyManaged,
                    InExtra=kept.Where(x=>x.Dir=="in").Select(x=>x.Rule).ToArray(),OutExtra=kept.Where(x=>x.Dir=="out").Select(x=>x.Rule).ToArray()
                };
            }).ToArray();
            long most=Math.Max(1,built.Length==0?1:built.Max(x=>x.Down+x.Up));
            foreach(var row in built)row.TrafficWidth=Math.Max(row.Down+row.Up>0?2:0,80d*(row.Down+row.Up)/most);
            var gone=ruleList.Where(x=>!string.IsNullOrEmpty(x.Path)&&!FirewallState.Exists(x.Path)).Select(x=>(x.App,x.Dir)).ToArray();
            return (built,gone,firewall.Report());
            });
            if(token.IsCancellationRequested)return;
            protectRows=rows;
            ShowProtect();
            protectStale=stale;
            protectStaleButton.Content=$"Remove {protectStale.Length} stale rule{(protectStale.Length==1?"":"s")}";protectStaleButton.Visibility=protectStale.Length>0?Visibility.Visible:Visibility.Collapsed;
            protectStaleButton.ToolTip="Pathweft rules for programs that are no longer on disk (old versions, uninstalled apps)";AutomationProperties.SetName(protectStaleButton,(string)protectStaleButton.Content);
            ShowFirewallReport(report,stale.Length,firewall.Error);
            await LoadMigrationAsync(rules,token);
            if(token.IsCancellationRequested)return;
            int blocked=rows.Count(x=>x.InBlocked||x.OutBlocked),missing=rows.Sum(x=>x.InRules.Concat(x.OutRules).Count(y=>!y.Present));
            string notice=firewall.EnforcementNotice;
            string warnings=(notice!=null?notice:"")
                +(missing>0?(notice!=null?" · ":"")+$"{missing} rule{(missing==1?" is":"s are")} missing from Windows Firewall (click Blocked, then block again to recreate)":"")
                +(firewall.Error!=null?(notice!=null||missing>0?" · ":"")+firewall.Error:"");
            protectSummary=(notice!=null?notice:protectOn?"Protect is on":"Protect is off: block rules are kept but disabled")
                +$" · {blocked} app{(blocked==1?"":"s")} with "+(firewall.EnforcementInactive||firewall.GroupPolicyManaged?"block rules":"blocks")
                +(protectStale.Length>0?$" · {protectStale.Length} stale Pathweft rule{(protectStale.Length==1?"":"s")} (Rules menu)":"")
                +" · The state includes every enabled Windows Firewall block rule; Rules shows the report";
            if(missing>0)ProtectSay(warnings,"Choose Allow, then Block, in the pill's menu to recreate."+(firewall.Error!=null?" "+firewall.Error:""),Said($"{missing:N0} rule{(missing==1?"":"s")} missing","TransferWarn"));
            else if(notice!=null)ProtectSay(warnings,firewall.GroupPolicyManaged?"Rules set on this PC do not take effect; the policy's rules do.":"",Said(notice,"RiskCaution"));
            else if(warnings.Length>0)protectStatus.Text=warnings;
            ShowProtectSwitch();
            protectLoaded=true;RefreshProtectCard();
        }
        catch(InvalidOperationException error)when(!token.IsCancellationRequested){protectStatus.Text=error.Message;RefreshProtectCard();}
        catch(OperationCanceledException){}
    }

    void ShowProtect()
    {
        string search=protectSearch.Text.Trim();
        IEnumerable<ProtectRow> rows=protectRows;
        if(search.Length>0)rows=rows.Where(r=>r.Name.Contains(search,StringComparison.CurrentCultureIgnoreCase)||r.Path?.Contains(search,StringComparison.CurrentCultureIgnoreCase)==true||r.Publisher?.Contains(search,StringComparison.CurrentCultureIgnoreCase)==true);
        rows=protectFilter.SelectedIndex switch
        {
            1=>rows.Where(r=>r.Down+r.Up>0||r.DownRate+r.UpRate>0||r.InBlocked||r.OutBlocked),
            2=>rows.Where(r=>r.InBlocked||r.OutBlocked),
            3=>rows.Where(r=>r.FirstSeen>=DateTimeOffset.UtcNow-NetworkDigest.Window),
            _=>rows
        };
        // NET-42, NET-59: a new program to review (NET-11) is marked in its Apps cell unless its notices are muted or snoozed.
        var state=networkDigestState;var now=DateTimeOffset.UtcNow;
        var review=networkDigest.Where(i=>i.Reason!=null&&state?.Quiet(i.App.Target,now)!=true).GroupBy(i=>i.App.Id).ToDictionary(g=>g.Key,g=>g.First().Reason);
        foreach(var row in protectRows)row.Review=row.Ids.Select(i=>review.TryGetValue(i,out var why)?why:null).FirstOrDefault(x=>x!=null);
        // NET-37: GlassWire's order, the apps with the most hosts first.
        // NET-50: GlassWire's groups: Active Apps (traffic in the last 24 hours or blocked) first, then the others.
        string chosen=protectFilter.SelectedIndex switch{2=>"Blocked Apps",3=>"New Apps",_=>"Active Apps"};
        var shown=rows.ToArray();
        foreach(var row in shown)row.Group=protectFilter.SelectedIndex==0&&!(row.Down+row.Up>0||row.DownRate+row.UpRate>0||row.InBlocked||row.OutBlocked)?"Inactive Apps":chosen;
        var ordered=shown.OrderBy(r=>r.Group=="Inactive Apps").ThenByDescending(r=>r.Hosts).ThenByDescending(r=>r.Down+r.Up).ThenBy(r=>r.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        var grouped=new ListCollectionView(ordered);grouped.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ProtectRow.Group)));
        protectRefreshing=true;protectList.ItemsSource=grouped;RestoreProtectExpanded(ordered);
    }

    // NET-74: the pill's menu: Allow and Block, the current state checked. An app Pathweft cannot block
    // shows why, with both choices disabled. NET-76: a block by another program's rule adds
    // "Open Windows Defender Firewall", where that rule is changed.
    ContextMenu PillMenu(ProtectRow row,string dir)
    {
        var menu=new ContextMenu();
        bool blocked=dir=="in"?row.InBlocked||row.InState=="blocked":row.OutBlocked||row.OutState=="blocked"; // a rule that is there, in force or not
        string traffic=dir=="in"?"incoming":"outgoing";
        bool byDefault=dir=="in"?row.InDefaultOnly:row.OutDefaultOnly;
        var foreign=dir=="in"?row.InForeign:row.OutForeign;
        if(row.Refusal!=null)menu.Items.Add(new MenuItem{Header="Cannot be blocked: "+row.Refusal,IsEnabled=false});
        foreach(bool block in new[]{false,true})
        {
            bool want=block;
            var item=new MenuItem{Header=want?"Block":"Allow",IsChecked=blocked==want,IsEnabled=row.Refusal==null&&!protectBusy,
                ToolTip=want?$"Block {traffic} traffic of {row.Name} with Pathweft's Windows Firewall rule"
                    :byDefault?$"Allow {traffic} traffic of {row.Name}: add Pathweft's allow rule (Windows Firewall's default blocks it on this network)"
                    :$"Allow {traffic} traffic of {row.Name}: remove Pathweft's block"};
            AutomationProperties.SetName(item,item.Header as string);
            item.Click+=(_,_)=>SetProtect(row,dir,want);
            menu.Items.Add(item);
        }
        if(foreign.Length>0)
        {
            menu.Items.Add(new Separator());
            var open=new MenuItem{Header="Open Windows Defender Firewall",ToolTip=$"\"{foreign[0].Name}\" ({FirewallState.GroupOf(foreign[0])}) blocks {traffic} traffic; change or disable it there"};
            AutomationProperties.SetName(open,"Open Windows Defender Firewall");
            open.Click+=(_,_)=>{try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mmc.exe","wf.msc"){UseShellExecute=true});}catch(System.ComponentModel.Win32Exception error){protectStatus.Text=error.Message;}};
            menu.Items.Add(open);
        }
        return menu;
    }

    // NET-74: Allow removes Pathweft's own block (and one kept from GlassWire); Block adds it unless it is there.
    // NET-76: Allow on a program that Windows Firewall's default blocks adds Pathweft's allow rule. A block by
    // another program's rule is explained, and its menu opens Windows Defender Firewall.
    void SetProtect(ProtectRow row,string dir,bool block)
    {
        if(protectBusy||row.Refusal!=null)return;
        var own=dir=="in"?row.InRules:row.OutRules;var foreign=dir=="in"?row.InForeign:row.OutForeign;
        bool kept=(dir=="in"?row.InExtra:row.OutExtra).Any(x=>x.Block);string traffic=dir=="in"?"incoming":"outgoing";
        if(block){if(own.Length==0)protectChange=ToggleProtectAsync(row,dir,true);return;}
        if(own.Length>0||kept||(dir=="in"?row.InDefault:row.OutDefault)){protectChange=ToggleProtectAsync(row,dir,false);return;}
        if(foreign.Length>0)
            ProtectSay($"{row.Name}: \"{foreign[0].Name}\" ({FirewallState.GroupOf(foreign[0])}) blocks {traffic} traffic; Pathweft has no block to remove. Change that rule in Windows Defender Firewall.",
                $"Change \"{foreign[0].Name}\" in Windows Defender Firewall.",Said(row.Name,"Muted"),Said("Blocked by another rule","TransferWarn"));
    }

    void ToggleProtect(ProtectRow row,string dir)
    {
        if(protectBusy||row.Refusal!=null)return;
        // NET-76: blocked only by Windows Firewall's default: the toggle allows it with Pathweft's allow rule.
        if(dir=="in"?row.InDefaultOnly:row.OutDefaultOnly){protectChange=ToggleProtectAsync(row,dir,false);return;}
        bool kept=(dir=="in"?row.InExtra:row.OutExtra).Any(x=>x.Block);
        protectChange=ToggleProtectAsync(row,dir,(dir=="in"?row.InRules:row.OutRules).Length==0&&!kept);
    }

    async Task ToggleProtectAsync(ProtectRow row,string dir,bool block)
    {
        protectBusy=true;protectList.IsEnabled=false;
        try
        {
            var existing=dir=="in"?row.InRules:row.OutRules;var foreign=dir=="in"?row.InForeign:row.OutForeign;
            string traffic=dir=="in"?"incoming":"outgoing";
            var kept=(dir=="in"?row.InExtra:row.OutExtra).Where(x=>x.Block).ToArray();
            bool folder=kept.Any(x=>!x.Migration);
            // NET-76: with no folder block left in the way, Allow lifts Windows Firewall's default with Pathweft's allow rule.
            bool allow=!block&&!folder&&(dir=="in"?row.InDefault:row.OutDefault);
            if(!block&&existing.Length==0&&kept.Length>0&&!allow)
            {
                foreach(var rule in kept.Where(x=>x.Migration))await networkClient.RequestAsync("protect_rule_remove",new{rule=rule.Rule},CancellationToken.None);
                if(kept.All(x=>x.Migration))ProtectSay($"{row.Name}: the {traffic} block kept from GlassWire removed.","",Said(row.Name,"Muted"),Said($"GlassWire {traffic} block removed","NetworkAllowed"));
                else ProtectSay($"{row.Name}: {traffic} traffic is blocked by a folder block; remove the folder in Rules to allow it.","Remove the folder in Rules to allow it.",Said(row.Name,"Muted"),Said("Blocked by a folder block","TransferWarn"));
            }
            else if(block)await networkClient.RequestAsync("protect_set",new{app=row.Id,dir,block=true},CancellationToken.None);
            else
            {
                foreach(var (app,_) in existing)await networkClient.RequestAsync("protect_set",new{app,dir,block=false},CancellationToken.None);
                foreach(var rule in kept.Where(x=>x.Migration))await networkClient.RequestAsync("protect_rule_remove",new{rule=rule.Rule},CancellationToken.None);
                if(allow)await networkClient.RequestAsync("protect_set",new{app=row.Id,dir,block=false,allow=true},CancellationToken.None);
            }
            if(block||existing.Length>0||kept.Length==0||allow)
            {
                if(block&&foreign.Length>0)ProtectSay($"{row.Name}: {traffic} traffic now also blocked by Pathweft, so it stays blocked if \"{foreign[0].Name}\" is removed.",
                    $"It stays blocked if \"{foreign[0].Name}\" is removed.",Said(row.Name,"Muted"),Said(Capital(traffic)+" blocked","TransferError"));
                else if(!block&&foreign.Length>0)ProtectSay($"{row.Name}: Pathweft's {traffic} block removed; \"{foreign[0].Name}\" ({FirewallState.GroupOf(foreign[0])}) still blocks it. Change that rule in Windows Defender Firewall.",
                    $"\"{foreign[0].Name}\" ({FirewallState.GroupOf(foreign[0])}) still blocks it. Change that rule in Windows Defender Firewall.",Said(row.Name,"Muted"),Said("Pathweft block removed","NetworkAllowed"),Said("Still blocked by another rule","TransferWarn"));
                else if(allow)ProtectSay($"{row.Name}: {traffic} traffic allowed with Pathweft's allow rule.","",Said(row.Name,"Muted"),Said(Capital(traffic)+" allowed","NetworkAllowed"),Said("Pathweft allow rule","Accent"));
                else ProtectSay($"{row.Name}: {traffic} traffic {(block?"blocked":"allowed")}.","",Said(row.Name,"Muted"),Said(Capital(traffic)+(block?" blocked":" allowed"),block?"TransferError":"NetworkAllowed"));
            }
        }
        catch(InvalidOperationException error){ProtectSay($"{row.Name}: {error.Message}",error.Message,Said(row.Name,"Muted"),Said("Failed","RiskHigh"));return;}
        finally{protectBusy=false;protectList.IsEnabled=true;}
        await ReloadProtectKeepingStatus();
    }

    // #46 item 5: the Rules report as interface: count tiles, the rules' owners as a stacked bar with a legend,
    // and the five checks as a two-column checklist with count badges (Remove stale on its row).
    void BuildFirewallReport(StackPanel stack)
    {
        protectReportError.SetResourceReference(TextBlock.ForegroundProperty,"RiskHigh");
        protectOwnersCaption.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        protectChecks.ColumnDefinitions.Add(new ColumnDefinition());protectChecks.ColumnDefinitions.Add(new ColumnDefinition());
        var note=new TextBlock{Text="Pathweft changes only its own rules, and GlassWire's when you move them with GlassWire rules. Other rules change in Windows Defender Firewall.",FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,0)};
        note.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        AutomationProperties.SetName(protectOwnerBar,"Rules by owner");AutomationProperties.SetName(protectChecks,"Rule checks");
        foreach(var part in new UIElement[]{protectReportError,protectReportTiles,protectOwnersCaption,protectOwnerBar,protectOwnerLegend,protectChecks,note})stack.Children.Add(part);
    }
    void ShowFirewallReport(FirewallReport report,int stale,string error)
    {
        protectReportData=report;
        protectReportError.Text=error??"";protectReportError.Visibility=error==null?Visibility.Collapsed:Visibility.Visible;
        protectReportTiles.Children.Clear();
        protectReportTiles.Children.Add(StatTile($"{report.Total:N0}","rules",null));
        protectReportTiles.Children.Add(StatTile($"{report.Enabled:N0}","enabled",null));
        protectReportTiles.Children.Add(StatTile($"{report.Blocks:N0}","block","RiskHigh"));
        protectReportTiles.Children.Add(StatTile($"{report.Allows:N0}","allow","NetworkAllowed"));
        // The owners: the six largest in accent shades, the rest together in the muted colour.
        protectOwnerBar.Children.Clear();protectOwnerBar.ColumnDefinitions.Clear();protectOwnerLegend.Children.Clear();
        var owners=report.Groups.Take(6).Select((g,i)=>(Name:g.Group,g.Rules,g.Blocks,Shade:OwnerShades[i],Brush:"Accent")).ToList();
        if(report.Groups.Length>6)owners.Add(($"{report.Groups.Length-6} more groups",report.Groups.Skip(6).Sum(g=>g.Rules),report.Groups.Skip(6).Sum(g=>g.Blocks),1,"Muted"));
        foreach(var owner in owners.Where(o=>o.Rules>0))
        {
            protectOwnerBar.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(owner.Rules,GridUnitType.Star)});
            var segment=new Border{Opacity=owner.Shade,Margin=new(0,0,protectOwnerBar.ColumnDefinitions.Count<owners.Count?2:0,0),CornerRadius=new(2),ToolTip=$"{owner.Name}: {owner.Rules:N0} rules, {owner.Blocks:N0} blocking"};
            segment.SetResourceReference(Border.BackgroundProperty,owner.Brush);Grid.SetColumn(segment,protectOwnerBar.ColumnDefinitions.Count-1);protectOwnerBar.Children.Add(segment);
            var swatch=new Border{Width=9,Height=9,CornerRadius=new(2),Opacity=owner.Shade,Margin=new(0,0,6,0),VerticalAlignment=VerticalAlignment.Center};swatch.SetResourceReference(Border.BackgroundProperty,owner.Brush);
            var name=new TextBlock{Text=owner.Name,FontSize=11,Margin=new(0,0,5,0),VerticalAlignment=VerticalAlignment.Center};name.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
            var count=new TextBlock{Text=$"{owner.Rules:N0}",FontSize=11,Margin=new(0,0,6,0),VerticalAlignment=VerticalAlignment.Center};count.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            Typography.SetNumeralAlignment(count,FontNumeralAlignment.Tabular);
            var item=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,0,14,4),Children={swatch,name,count}};
            // NET-72: the blocking count as a chip.
            if(owner.Blocks>0){var blocking=PerformanceDetailBar.Chip($"{owner.Blocks:N0} blocking","TransferError");blocking.Margin=new(0,0,0,0);item.Children.Add(blocking);}
            AutomationProperties.SetName(item,$"{owner.Name}: {owner.Rules:N0} rules, {owner.Blocks:N0} blocking");protectOwnerLegend.Children.Add(item);
        }
        protectOwnerBar.Visibility=protectOwnersCaption.Visibility=protectOwnerBar.ColumnDefinitions.Count>0?Visibility.Visible:Visibility.Collapsed;
        // The checks, two per row.
        protectChecks.Children.Clear();protectChecks.RowDefinitions.Clear();protectReportRemove=null;
        var checks=new (string Name,int Count,string Found,string Clear)[]
        {
            ("Duplicates",report.DuplicateSets,$"{report.DuplicateRules:N0} enabled rules repeat the same program, direction and action","No enabled rule repeats another"),
            ("Missing programs",report.MissingPrograms,"Enabled rules name a program file that is not there","Every enabled rule's program is there"),
            ("Overridden allows",report.Shadowed,"Programs and directions with an allow and a block rule; the block wins","No allow rule is beaten by a block"),
            ("Group Policy locked",report.Locked,"Rules set by policy; change them in Group Policy","No rule is set by policy"),
            ("Stale Pathweft rules",stale,"Pathweft rules for programs no longer on disk","No stale Pathweft rules"),
        };
        for(int i=0;i<checks.Length;i++)
        {
            if(i%2==0)protectChecks.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var (title,found,yes,no)=checks[i];string brush=found>0?"RiskCaution":"NetworkAllowed";
            var badgeText=new TextBlock{Text=$"{found:N0}",FontSize=11,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center};badgeText.SetResourceReference(TextBlock.ForegroundProperty,brush);
            Typography.SetNumeralAlignment(badgeText,FontNumeralAlignment.Tabular);
            var badge=new Border{MinWidth=26,CornerRadius=new(9),BorderThickness=new(1),Padding=new(6,1,6,1),Margin=new(0,1,8,0),VerticalAlignment=VerticalAlignment.Top,Child=badgeText};
            badge.SetResourceReference(Border.BorderBrushProperty,brush);badge.SetResourceReference(Border.BackgroundProperty,"Palette.14FFFFFF");
            var heading=new TextBlock{Text=title,FontSize=12,FontWeight=FontWeights.SemiBold};heading.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
            var detail=new TextBlock{Text=found>0?yes:no,FontSize=11,TextWrapping=TextWrapping.Wrap};detail.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            var text=new StackPanel{Children={heading,detail}};
            if(title=="Stale Pathweft rules"&&found>0)
            {
                var remove=new Button{Content="Remove stale",Margin=new(0,4,0,0),HorizontalAlignment=HorizontalAlignment.Left,Padding=new(8,2,8,2),IsEnabled=!protectBusy};
                remove.SetResourceReference(StyleProperty,"AuxiliaryAction");AutomationProperties.SetName(remove,$"Remove {found} stale Pathweft rule{(found==1?"":"s")}");
                remove.Click+=(_,_)=>RemoveStale();text.Children.Add(remove);protectReportRemove=remove;
            }
            var row=new DockPanel{Margin=new(0,8,12,0)};DockPanel.SetDock(badge,Dock.Left);row.Children.Add(badge);row.Children.Add(text);
            AutomationProperties.SetName(row,$"{title}: {found:N0}");
            Grid.SetRow(row,i/2);Grid.SetColumn(row,i%2);protectChecks.Children.Add(row);
        }
    }
    static readonly double[] OwnerShades={1,.66,.42,.28,.19,.13};

    void RemoveStale()
    {
        if(protectBusy||protectStale.Length==0)return;
        protectChange=RemoveStaleAsync();
    }

    async Task RemoveStaleAsync()
    {
        protectBusy=true;protectStaleButton.IsEnabled=false;if(protectReportRemove!=null)protectReportRemove.IsEnabled=false;int removed=0;
        try
        {
            foreach(var (app,dir) in protectStale){await networkClient.RequestAsync("protect_set",new{app,dir,block=false},CancellationToken.None);removed++;}
            ProtectSay($"Removed {removed} stale Pathweft rule{(removed==1?"":"s")}.","",Said($"{removed:N0} stale rule{(removed==1?"":"s")} removed","NetworkAllowed"));
        }
        catch(InvalidOperationException error){ProtectSay($"Removed {removed}; "+error.Message,error.Message,Said($"{removed:N0} removed",removed>0?"NetworkAllowed":"Muted"),Said("Failed","RiskHigh"));}
        finally{protectBusy=false;protectStaleButton.IsEnabled=true;}
        await ReloadProtectKeepingStatus();
    }

    void SwitchProtect()
    {
        if(protectBusy)return;
        protectChange=SwitchProtectAsync();
    }

    async Task SwitchProtectAsync()
    {
        protectBusy=true;protectSwitch.IsEnabled=false;
        try
        {
            var answer=await networkClient.RequestAsync("protect_enable",new{on=!protectOn},CancellationToken.None);
            int failures=answer is {} a&&a.TryGetProperty("failures",out var f)&&f.ValueKind==JsonValueKind.Array?f.GetArrayLength():0;
            if(answer==null)protectStatus.Text=networkClient.LastError??"The network monitor service is not running.";
            else ProtectSay($"Protect turned {(protectOn?"off":"on")}"+(failures>0?$"; {failures} rule{(failures==1?"":"s")} could not be changed":"")+".","",
                failures>0?new[]{Said(protectOn?"Protect off":"Protect on",protectOn?"Muted":"NetworkAllowed"),Said($"{failures:N0} rule{(failures==1?"":"s")} not changed","RiskHigh")}
                    :new[]{Said(protectOn?"Protect off":"Protect on",protectOn?"Muted":"NetworkAllowed")});
        }
        catch(InvalidOperationException error){protectStatus.Text=error.Message;return;}
        finally{protectBusy=false;protectSwitch.IsEnabled=true;}
        await ReloadProtectKeepingStatus();
    }

    static (long In,long Out)[] Merge((long In,long Out)[][] all)
    {
        if(all.Length==0)return null;
        var sum=new (long In,long Out)[all.Max(a=>a.Length)];
        foreach(var a in all)for(int i=0;i<a.Length;i++)sum[i]=(sum[i].In+a[i].In,sum[i].Out+a[i].Out);
        return sum;
    }

    // NET-50: the Hosts cell as GlassWire's: the top host's flag and name, then "+N more" as a button listing the app's hosts.
    DataTemplate HostsCell()
    {
        var dock=new FrameworkElementFactory(typeof(DockPanel));dock.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        var more=new FrameworkElementFactory(typeof(Button));more.SetValue(DockPanel.DockProperty,Dock.Right);
        more.SetValue(Control.FontSizeProperty,11d);more.SetValue(Control.PaddingProperty,new Thickness(8,1,8,2));more.SetValue(FrameworkElement.MinHeightProperty,18d);more.SetValue(FrameworkElement.MarginProperty,new Thickness(6,0,0,0));
        more.SetBinding(ContentControl.ContentProperty,new Binding("MoreText"));more.SetBinding(AutomationProperties.NameProperty,new Binding("MoreText"));more.SetValue(FrameworkElement.ToolTipProperty,"Show the app's hosts");
        var chip=new ControlTemplate(typeof(Button));var pill=new FrameworkElementFactory(typeof(Border),"pill");pill.SetValue(Border.CornerRadiusProperty,new CornerRadius(9));
        pill.SetValue(Border.BackgroundProperty,new DynamicResourceExtension("CardBorder"));pill.SetValue(Border.PaddingProperty,new TemplateBindingExtension(Control.PaddingProperty));
        var chipText=new FrameworkElementFactory(typeof(ContentPresenter));chipText.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);pill.AppendChild(chipText);chip.VisualTree=pill;
        var hover=new Trigger{Property=UIElement.IsMouseOverProperty,Value=true};hover.Setters.Add(new Setter(Border.BackgroundProperty,new DynamicResourceExtension("Palette.2EFFFFFF"),"pill"));chip.Triggers.Add(hover);
        var hideMore=new Style(typeof(Button));hideMore.Setters.Add(new Setter(Control.TemplateProperty,chip));hideMore.Setters.Add(new Setter(FrameworkElement.CursorProperty,System.Windows.Input.Cursors.Hand));
        hideMore.Setters.Add(new Setter(Control.ForegroundProperty,new DynamicResourceExtension("Palette.E8EEF6")));
        var noMore=new DataTrigger{Binding=new Binding("MoreText"),Value=""};noMore.Setters.Add(new Setter(VisibilityProperty,Visibility.Collapsed));hideMore.Triggers.Add(noMore);
        more.SetValue(StyleProperty,hideMore);
        more.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler((sender,_)=>{if(sender is FrameworkElement b&&b.DataContext is ProtectRow row)ShowAppHosts(row,b);}));
        dock.AppendChild(more);
        var flag=new FrameworkElementFactory(typeof(Image));flag.SetValue(FrameworkElement.WidthProperty,16d);flag.SetValue(FrameworkElement.HeightProperty,11d);flag.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,6,0));
        flag.SetValue(DockPanel.DockProperty,Dock.Left);flag.SetBinding(Image.SourceProperty,new Binding("TopFlag"));dock.AppendChild(flag);
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("TopName"));text.SetBinding(FrameworkElement.ToolTipProperty,new Binding("TopName"));
        text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);dock.AppendChild(text);
        return new DataTemplate{VisualTree=dock};
    }

    void BuildAppHostsPopup()
    {
        var card=new Border{CornerRadius=new(8),BorderThickness=new(1),Padding=new(0,6,0,6),Width=480,Margin=new(0,0,8,8),Focusable=true};
        card.SetResourceReference(Border.BackgroundProperty,"Palette.1C2029");card.SetResourceReference(Border.BorderBrushProperty,"Palette.2EFFFFFF");
        card.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"Palette.E8EEF6");
        card.Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=14,ShadowDepth=3,Opacity=0.45};
        static TextBlock Muted(string text){var t=new TextBlock{Text=text,FontSize=12,VerticalAlignment=VerticalAlignment.Center};t.SetResourceReference(TextBlock.ForegroundProperty,"Muted");return t;}
        var stack=new StackPanel();card.Child=stack;
        var head=CountryRow(null,Muted("Host"),Muted("Apps"),Muted("\u2193"),Muted("\u2191"));head.Margin=new(12,0,12,4);((FrameworkElement)head.Children[1]).HorizontalAlignment=HorizontalAlignment.Center;stack.Children.Add(head);
        stack.Children.Add(new ScrollViewer{Content=protectHostRows,MaxHeight=300,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        card.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape){protectHostsPopup.IsOpen=false;e.Handled=true;}};
        protectHostsPopup.Child=card;
    }

    void ShowAppHosts(ProtectRow row,FrameworkElement at)
    {
        protectHostsPopup.PlacementTarget=at;protectHostRows.Children.Clear();
        protectHostsLoad=LoadAppHostsAsync(row);
    }

    async Task LoadAppHostsAsync(ProtectRow row)
    {
        NetworkHostRow[] hosts;
        try{hosts=await ProtectHostsAsync(row);}
        catch(InvalidOperationException error){ProtectSay($"{row.Name}: {error.Message}",error.Message,Said(row.Name,"Muted"),Said("Failed","RiskHigh"));return;}
        static TextBlock Text(string t)=>new(){Text=t,FontSize=12,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
        foreach(var h in hosts)
        {
            bool onePort=h.Ports.Length>0&&!h.Ports.Contains(',');
            var name=Text(onePort?$"{h.Host}:{h.Ports}":h.Host);name.ToolTip=(h.Host==h.Address?h.Address:$"{h.Host}\n{h.Address}")+(h.Ports.Length==0?"":$"\nPorts {h.Ports}");
            var flag=h.Country==null?null:NetworkGeo.Flag(h.Country);
            FrameworkElement icon=row.Icon!=null?new Image{Source=row.Icon,Width=16,Height=16,VerticalAlignment=VerticalAlignment.Center}:new TextBlock{Text="\uE71D",FontFamily=new("Segoe Fluent Icons"),FontSize=13,VerticalAlignment=VerticalAlignment.Center};
            icon.HorizontalAlignment=HorizontalAlignment.Center;icon.ToolTip=row.Name;
            var line=CountryRow(flag==null?null:new Image{Source=flag,Width=16,Height=11,VerticalAlignment=VerticalAlignment.Center},name,icon,Text(MainWindow.Fmt(h.In)),Text(MainWindow.Fmt(h.Out)));
            AutomationProperties.SetName(line,$"{name.Text}: download {MainWindow.Fmt(h.In)}, upload {MainWindow.Fmt(h.Out)}");
            protectHostRows.Children.Add(line);
        }
        if(hosts.Length==0)protectHostRows.Children.Add(CountryRow(null,Text("No hosts in the last 24 hours"),null,null,null));
        protectHostsPopup.IsOpen=true;protectHostsPopup.Child?.Focus();
    }

    // NET-50: the Rules menu: the report, folder blocks, GlassWire's rules and stale rules, Windows Defender Firewall.
    ContextMenu ProtectRulesMenu()
    {
        var menu=new ContextMenu();
        var report=new MenuItem{Header="Rules report",IsCheckable=true,IsChecked=protectReport.Visibility==Visibility.Visible};
        report.Click+=(_,_)=>protectReport.Visibility=protectReport.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;menu.Items.Add(report);
        var folder=new MenuItem{Header="Block a folder"};
        foreach(var (label,dir) in new[]{("Block outgoing traffic of a folder's programs…","out"),("Block incoming traffic of a folder's programs…","in"),("Block both directions…","both")})
        {var item=new MenuItem{Header=label};item.Click+=(_,_)=>PickFolder(dir);folder.Items.Add(item);}
        menu.Items.Add(folder);
        if(protectMigrateButton.Visibility==Visibility.Visible){var glassWire=new MenuItem{Header="GlassWire rules…"};glassWire.Click+=(_,_)=>protectMigrateButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));menu.Items.Add(glassWire);}
        if(protectStaleButton.Visibility==Visibility.Visible){var stale=new MenuItem{Header=protectStaleButton.Content as string,ToolTip=protectStaleButton.ToolTip};stale.Click+=(_,_)=>RemoveStale();menu.Items.Add(stale);}
        menu.Items.Add(new Separator());
        var firewall=new MenuItem{Header="Open Windows Defender Firewall"};
        firewall.Click+=(_,_)=>{try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mmc.exe","wf.msc"){UseShellExecute=true});}catch(System.ComponentModel.Win32Exception error){protectStatus.Text=error.Message;}};
        menu.Items.Add(firewall);
        return menu;
    }

    // NET-50: GlassWire's group header: a chevron and the group's name; a click collapses or expands it.
    static Style ProtectGroupStyle()
    {
        var template=new ControlTemplate(typeof(GroupItem));
        var stack=new FrameworkElementFactory(typeof(StackPanel));
        var toggle=new FrameworkElementFactory(typeof(ToggleButton),"toggle");toggle.SetValue(ToggleButton.IsCheckedProperty,true);toggle.SetValue(Control.TemplateProperty,PlainToggle());toggle.SetValue(FrameworkElement.CursorProperty,System.Windows.Input.Cursors.Hand);toggle.SetValue(Control.ForegroundProperty,new DynamicResourceExtension("Palette.E8EEF6"));
        toggle.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Stretch);toggle.SetValue(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Left);toggle.SetValue(Control.PaddingProperty,new Thickness(6,6,6,6));
        var head=new FrameworkElementFactory(typeof(StackPanel));head.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
        var chevron=new FrameworkElementFactory(typeof(TextBlock),"chev");chevron.SetValue(TextBlock.TextProperty,"\uE70D");chevron.SetValue(TextBlock.FontFamilyProperty,new FontFamily("Segoe Fluent Icons"));
        chevron.SetValue(TextBlock.FontSizeProperty,10d);chevron.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,10,0));chevron.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);head.AppendChild(chevron);
        var name=new FrameworkElementFactory(typeof(TextBlock));name.SetBinding(TextBlock.TextProperty,new Binding("Name"));name.SetValue(TextBlock.FontSizeProperty,13d);name.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);head.AppendChild(name);
        toggle.AppendChild(head);stack.AppendChild(toggle);
        var items=new FrameworkElementFactory(typeof(ItemsPresenter),"items");stack.AppendChild(items);
        template.VisualTree=stack;
        var collapsed=new Trigger{SourceName="toggle",Property=ToggleButton.IsCheckedProperty,Value=false};
        collapsed.Setters.Add(new Setter(TextBlock.TextProperty,"\uE76C","chev"));collapsed.Setters.Add(new Setter(VisibilityProperty,Visibility.Collapsed,"items"));template.Triggers.Add(collapsed);
        var style=new Style(typeof(GroupItem));style.Setters.Add(new Setter(Control.TemplateProperty,template));
        return style;
    }

    static ControlTemplate PlainToggle()
    {
        var template=new ControlTemplate(typeof(ToggleButton));
        var border=new FrameworkElementFactory(typeof(Border));border.SetValue(Border.BackgroundProperty,Brushes.Transparent);border.SetValue(Border.PaddingProperty,new TemplateBindingExtension(Control.PaddingProperty));
        var content=new FrameworkElementFactory(typeof(ContentPresenter));content.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);border.AppendChild(content);
        template.VisualTree=border;return template;
    }

    async Task ReloadProtectKeepingStatus()
    {
        string said=protectStatus.Text;var saidSummary=protectSaid is {} before&&before.Text==said?before:(MaintenanceStatusBar.Summary?)null;
        protectCancel?.Cancel();var cancel=protectCancel=new CancellationTokenSource();
        await (protectLoad=LoadProtectAsync(cancel.Token));
        string now=protectStatus.Text;var nowSummary=protectSaid is {} after&&after.Text==now&&now.Length>0?after:(MaintenanceStatusBar.Summary?)null;
        if(said.Length==0)return;
        // The action's result stays; a load warning joins it.
        if(saidSummary is {} first)
            ProtectSay(now.Length==0?said:said+" "+now,string.Join(" ",new[]{first.Note,now.Length==0?"":nowSummary?.Note??now}.Where(x=>x.Length>0)),[..first.Pills,..(nowSummary?.Pills??[])]);
        else protectStatus.Text=now.Length==0?said:said+" "+now;
    }
}

public sealed class ProtectRow
{
    public long Id{get;init;}
    public long[] Ids{get;init;}
    public string Name{get;init;}
    public string Path{get;init;}
    public string Kind{get;init;}
    public ImageSource Icon{get;init;}
    public string Publisher{get;init;}
    public string Version{get;init;}
    public long Down{get;init;}
    public long Up{get;init;}
    public double DownRate{get;init;}
    public double UpRate{get;init;}
    public long Hosts{get;init;}
    public string TopHost{get;init;}
    // NET-42: the earliest and latest activity of the program's identities; the notices' target (NET-11).
    public DateTimeOffset? FirstSeen{get;init;}
    public DateTimeOffset? LastSeen{get;init;}
    public string Target{get;init;}
    public string Review{get;set;}
    public string FirstSeenText=>Short(FirstSeen);
    public string LastSeenText=>Short(LastSeen);
    static string Short(DateTimeOffset? time)=>time?.ToLocalTime() is not {} t?"":t.Year==DateTime.Now.Year?t.ToString("d MMM HH:mm"):t.ToString("d MMM yyyy");
    public Visibility ReviewVisibility=>Review==null?Visibility.Collapsed:Visibility.Visible;
    public string FirstSeenTip=>FirstSeen==null?"":"First seen "+FirstSeenText;
    public string ReviewTip=>Review==null?null:$"To review: {Review}. First seen {FirstSeenText}. Nothing was blocked.";
    public string Refusal{get;init;}
    public bool On{get;init;}
    public (long App,bool Present)[] InRules{get;init;}=[];
    public (long App,bool Present)[] OutRules{get;init;}=[];
    public FirewallRule[] InForeign{get;init;}=[];
    public FirewallRule[] OutForeign{get;init;}=[];
    public ProtectExtra[] InExtra{get;init;}=[];
    public ProtectExtra[] OutExtra{get;init;}=[];
    public int CurrentProfiles{get;init;}=FirewallRule.All;
    // NET-37: Windows Firewall's default for the direction blocks this program on the current network (no enabled allow rule).
    public bool InDefault{get;init;}
    public bool OutDefault{get;init;}
    // PC-25: non-null when Windows Firewall is off, managed by another program, or unknown;
    // FirewallInactive is true only when off or managed by another program (not when unknown or Group Policy).
    // PolicyOnly: a Group Policy ignores the rules of this PC.
    public string FirewallNotice{get;init;}
    public bool FirewallInactive{get;init;}
    public bool PolicyOnly{get;init;}
    public double TrafficWidth{get;set;}
    public bool Changeable=>Refusal==null;
    public bool InBlocked=>InRules.Length>0||InForeign.Length>0||InExtra.Any(x=>x.Block);
    public bool OutBlocked=>OutRules.Length>0||OutForeign.Length>0||OutExtra.Any(x=>x.Block);
    public bool InDefaultOnly=>!InBlocked&&InDefault;
    public bool OutDefaultOnly=>!OutBlocked&&OutDefault;
    public string InText=>FirewallEnforcement.PillText(InRules,InForeign,InExtra,InDefault,FirewallInactive,PolicyOnly);
    public string OutText=>FirewallEnforcement.PillText(OutRules,OutForeign,OutExtra,OutDefault,FirewallInactive,PolicyOnly);
    public string InState=>FirewallEnforcement.InForce(InBlocked,InForeign,InDefault,FirewallInactive,PolicyOnly)?"blocked":"allowed";
    public string OutState=>FirewallEnforcement.InForce(OutBlocked,OutForeign,OutDefault,FirewallInactive,PolicyOnly)?"blocked":"allowed";
    public bool Fixed=>Refusal!=null;
    public string InName=>$"{Name} incoming: {InText}";
    public string OutName=>$"{Name} outgoing: {OutText}";
    public string InTip=>FirewallInactive||PolicyOnly&&InState!="blocked"?FirewallEnforcement.InactiveTip(FirewallNotice,"incoming",InBlocked):Full(InRules,InForeign,InExtra,"incoming",InDefaultOnly);
    public string OutTip=>FirewallInactive||PolicyOnly&&OutState!="blocked"?FirewallEnforcement.InactiveTip(FirewallNotice,"outgoing",OutBlocked):Full(OutRules,OutForeign,OutExtra,"outgoing",OutDefaultOnly);
    string Full((long App,bool Present)[] rules,FirewallRule[] foreign,ProtectExtra[] extra,string dir,bool defaultOnly)=>
        Refusal==null&&defaultOnly?$"Blocked by Windows Firewall's default for {dir} traffic on this network: no enabled rule allows this program. Choose Allow in its menu to add Pathweft's allow rule."
        :Refusal==null&&rules.Length==0&&foreign.Length==0&&extra.Any(x=>x.Block)?"Blocked."+Kept(extra,dir):Tip(rules,foreign,dir)+Kept(extra,dir);
    static string Kept(ProtectExtra[] extra,string dir)
    {
        string text="";
        foreach(var x in extra)
            text+=x.Migration?$" Pathweft keeps GlassWire's {dir} {x.Action} ({FirewallState.ProfileText(x.Profiles)}) as its rule \"{x.Rule}\"."+(x.Block?" Choose Allow in its menu to remove it.":"")
                :x.Allowed?$" Allowed by Pathweft's rule \"{x.Rule}\"; choose Block in its menu to replace it."
                :$" Blocked by Pathweft's folder block (\"{x.Rule}\"); remove the folder in Rules to allow it.";
        return text;
    }
    string Tip((long App,bool Present)[] rules,FirewallRule[] foreign,string dir)
    {
        string others=string.Join("; ",foreign.Take(4).Select(r=>$"\"{r.Name}\" ({FirewallState.GroupOf(r)}{(r.Locked?", Group Policy, locked":"")}; {FirewallState.ProfileText(r.ProfileMask)}{((r.ProfileMask&CurrentProfiles)==0?", not on the current network":"")})"))
            +(foreign.Length>4?$"; {foreign.Length-4} more":"");
        string by=foreign.Length==0?"":$" Also blocked by rules not created by Pathweft: {others}.";
        if(Refusal!=null)return "Cannot be blocked. "+Refusal+by;
        if(rules.Length==0&&foreign.Length==0)return $"Allowed: no enabled Windows Firewall rule blocks {dir} traffic of this program. Click for Allow or Block.";
        if(rules.Length==0)return $"Blocked by rules not created by Pathweft: {others}. Pathweft does not change them (use Windows Defender Firewall). Choose Block in its menu to block it in Pathweft too, so it stays blocked if those rules are removed.";
        return $"Blocked: Pathweft's Windows Firewall rule blocks {dir} traffic of {Path}"+(On?"":" (Protect is off, so the rule is disabled)")
            +(rules.Any(r=>!r.Present)?". The rule is missing from Windows Firewall":"")+"."+by+" Choose Allow in its menu to remove Pathweft's block.";
    }
    public string PublisherText=>Version==null?Publisher:$"{Publisher} · {Version}";
    public string VersionText=>Version??"";
    public string HostsText=>Hosts==0?"":Hosts==1?TopHost:$"{TopHost}  +{Hosts-1:N0} more";
    // NET-50: GlassWire's short rates (38 B/s, 2 KB/s).
    public string DownRateText=>Rate(DownRate);
    public string UpRateText=>Rate(UpRate);
    static string Rate(double b)=>b<=0?"":b<1000?$"{b:0} B/s":MainWindow.Fmt((long)b)+"/s";
    public string TopName=>TopHost??"";
    public string MoreText=>Hosts>1?$"+{Hosts-1:N0} more":"";
    public ImageSource TopFlag=>TopCountry==null?null:NetworkGeo.Flag(TopCountry);
    public string TopCountry{get;init;}
    // NET-50: the Traffic column's chart: download and upload per half hour over the last 24 hours.
    public (long In,long Out)[] Series{get;init;}
    public string Group{get;set;}
    public string TrafficTip=>(Down+Up==0?"No traffic":"Traffic "+MainWindow.Fmt(Down+Up))+" in the last 24 hours: download "+MainWindow.Fmt(Down)+", upload "+MainWindow.Fmt(Up);
    public string TrafficText=>Down+Up==0?"":MainWindow.Fmt(Down+Up);
}

// NET-50: a row's traffic over the last 24 hours, download below and upload stacked above, scaled to the row's busiest half hour.
sealed class ProtectSparkline:FrameworkElement
{
    public static readonly DependencyProperty RowProperty=DependencyProperty.Register(nameof(Row),typeof(ProtectRow),typeof(ProtectSparkline),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender));
    public ProtectRow Row{get=>(ProtectRow)GetValue(RowProperty);set=>SetValue(RowProperty,value);}
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        var row=Row;double w=ActualWidth,h=ActualHeight;
        if(row==null||w<2||h<2)return;
        if(row.Series is not {Length:>1} series)
        {
            if(row.TrafficText.Length==0)return;
            var text=new FormattedText(row.TrafficText,System.Globalization.CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),12,TryFindResource("Palette.E8EEF6") as Brush??Brushes.White,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text,new Point(0,(h-text.Height)/2));return;
        }
        double most=Math.Max(1,series.Max(x=>x.In+x.Out));
        var baseline=TryFindResource("CardBorder") as Brush;if(baseline!=null)dc.DrawRectangle(baseline,null,new Rect(0,h-1,w,1));
        Geometry Area(Func<(long In,long Out),double> top,Func<(long In,long Out),double> bottom)
        {
            var g=new StreamGeometry();
            using(var c=g.Open())
            {
                double X(int i)=>i*(w-1)/(series.Length-1);double Y(double v)=>h-1-(h-2)*v/most;
                c.BeginFigure(new Point(X(0),Y(bottom(series[0]))),true,true);
                for(int i=0;i<series.Length;i++)c.LineTo(new Point(X(i),Y(top(series[i]))),true,false);
                for(int i=series.Length-1;i>=0;i--)c.LineTo(new Point(X(i),Y(bottom(series[i]))),false,false);
            }
            g.Freeze();return g;
        }
        if(TryFindResource("Accent") is Brush down)dc.DrawGeometry(down,null,Area(x=>x.In,_=>0));
        if(TryFindResource("TransferWarn") is Brush up)dc.DrawGeometry(up,null,Area(x=>x.In+x.Out,x=>x.In));
    }
}
