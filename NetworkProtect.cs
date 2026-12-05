using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace FileExplorer;

// NET-19, NET-37: Protect, GlassWire's per-app firewall table in Pathweft's palette and fonts.
// Every app the service knows, with In and Out Connections pills (Allowed or Blocked; a click
// toggles; Blocked also when Windows Firewall's default blocks the program and no rule allows it),
// version, first and last seen, hosts over the last 24 hours, current rates and a traffic bar, most
// hosts first; a new program to review is marked in First Seen, and each row's menu mutes or snoozes
// its notices (NET-42; the digest card is gone). A block is a Windows Firewall rule the network service creates for
// the app's program path; Pathweft sends protect_set and protect_enable only from
// these controls, never from MCP or the command line. Rules kept from a GlassWire
// migration and folder blocks (NetworkMigration.cs) count as Pathweft's own.
internal sealed partial class PerformancePanel
{
    readonly Grid protectPage=new(){Margin=new(0,10,0,0)};
    readonly Button protectSwitch=new();
    readonly ComboBox protectFilter=new(){MinWidth=110};
    readonly TextBox protectSearch=new(){MinWidth=200};
    readonly ListView protectList=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent};
    readonly TextBlock protectStatus=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,0)};
    readonly Button protectRulesButton=new(),protectStaleButton=new();
    readonly Border protectReport=new(){Visibility=Visibility.Collapsed,Padding=new(12,8,12,8),Margin=new(0,8,0,4),CornerRadius=new(6),BorderThickness=new(1)};
    readonly TextBlock protectReportText=new(){FontSize=12,TextWrapping=TextWrapping.Wrap};
    FirewallState protectFirewall=new();
    (long App,string Dir)[] protectStale=[];
    ProtectRow[] protectRows=[];
    bool protectOn=true,protectBusy,protectLoaded;
    CancellationTokenSource protectCancel;Task protectLoad=Task.CompletedTask,protectChange=Task.CompletedTask;
    static readonly string[] ProtectNeverBlock={"svchost.exe","lsass.exe","services.exe","tailscaled.exe","tailscale-ipn.exe","pathweft-netd.exe","pathweft.exe"};
#if DEBUG
    internal Grid ProtectPageForVerification=>protectPage;
    internal Task ProtectLoadForVerification=>protectLoad;
    internal ProtectRow[] ProtectRowsForVerification=>protectRows;
    internal ProtectRow[] ProtectShownForVerification=>protectList.ItemsSource as ProtectRow[]??[];
    internal string ProtectStatusForVerification=>protectStatus.Text;
    internal bool ProtectOnForVerification=>protectOn;
    internal void ProtectFilterForVerification(int index)=>protectFilter.SelectedIndex=index;
    internal Task ProtectToggleForVerification(ProtectRow row,string dir){ToggleProtect(row,dir);return protectChange;}
    internal Task ProtectSwitchForVerification(){SwitchProtect();return protectChange;}
    internal string ProtectReportForVerification=>protectReportText.Text;
    internal bool ProtectReportShownForVerification{get=>protectReport.Visibility==Visibility.Visible;set=>protectReport.Visibility=value?Visibility.Visible:Visibility.Collapsed;}
    internal int ProtectStaleForVerification=>protectStale.Length;
    internal Task ProtectRemoveStaleForVerification(){RemoveStale();return protectChange;}
    internal MenuItem[] ProtectMenuForVerification(ProtectRow row)=>ProtectMenu(row);
    internal Task ProtectReloadForVerification(){LoadProtect();return protectLoad;}
    internal string[] ProtectHeadersForVerification=>((GridView)protectList.View).Columns.Select(c=>c.Header as string).ToArray();
    internal bool ProtectDigestCardForVerification=>logPage.Parent!=null;
#endif

    void BuildProtect()
    {
        protectPage.RowDefinitions.Add(new(){Height=GridLength.Auto});protectPage.RowDefinitions.Add(new(){Height=GridLength.Auto});protectPage.RowDefinitions.Add(new(){Height=GridLength.Auto});protectPage.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        // NET-37: GlassWire's Protect bar: captioned groups (Firewall with its switch, Firewall Mode,
        // Search), the filter, then Rules and the other actions at the right. The last child is a
        // fill spacer: the migration buttons insert before it (NetworkMigration.cs).
        var bar=new DockPanel{LastChildFill=true};protectPage.Children.Add(bar);
        FrameworkElement Captioned(string caption,FrameworkElement control)
        {
            var group=new StackPanel{Margin=new(0,0,16,6),VerticalAlignment=VerticalAlignment.Bottom};
            var text=new TextBlock{Text=caption,FontSize=11,Margin=new(0,0,0,3)};text.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            group.Children.Add(text);control.Margin=new Thickness(0);group.Children.Add(control);
            DockPanel.SetDock(group,Dock.Left);bar.Children.Add(group);return group;
        }
        protectSwitch.SetResourceReference(StyleProperty,"Ghost");protectSwitch.Padding=new Thickness(0);protectSwitch.MinHeight=32;
        protectSwitch.HorizontalAlignment=HorizontalAlignment.Left;protectSwitch.Click+=(_,_)=>SwitchProtect();ShowProtectSwitch();
        Captioned("Firewall",protectSwitch);
        var mode=new ComboBox{ItemsSource=new[]{"Click to Block"},SelectedIndex=0,MinHeight=32,MinWidth=150,ToolTip="Click an app's In or Out to block or allow it."};
        mode.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(mode,"Firewall mode");
        Captioned("Firewall Mode",mode);
        protectSearch.SetResourceReference(StyleProperty,"PerformanceFilter");protectSearch.Tag="Search apps";protectSearch.MinHeight=32;
        AutomationProperties.SetName(protectSearch,"Search Protect apps");protectSearch.TextChanged+=(_,_)=>ShowProtect();
        Captioned("Search",protectSearch);
        protectFilter.ItemsSource=new[]{"All apps","Active apps","Blocked apps","New apps"};protectFilter.SelectedIndex=1;protectFilter.MinHeight=32;
        protectFilter.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(protectFilter,"Filter apps");protectFilter.ToolTip="Active apps: traffic in the last 24 hours. New apps: first seen in the last 7 days.";
        protectFilter.SelectionChanged+=(_,_)=>ShowProtect();
        Captioned("Show",protectFilter);
        NetworkToggle(protectRulesButton,"Rules","Show the Windows Firewall rules report","\ue9d9");protectRulesButton.Margin=new Thickness(0,0,0,6);protectRulesButton.VerticalAlignment=VerticalAlignment.Bottom;
        protectRulesButton.Click+=(_,_)=>{protectReport.Visibility=protectReport.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;protectRulesButton.Tag=protectReport.Visibility==Visibility.Visible?"on":null;};
        DockPanel.SetDock(protectRulesButton,Dock.Right);bar.Children.Add(protectRulesButton);
        protectStaleButton.Visibility=Visibility.Collapsed;protectStaleButton.Margin=new Thickness(0,0,6,6);protectStaleButton.MinHeight=32;protectStaleButton.Padding=new Thickness(10,0,10,0);
        protectStaleButton.VerticalAlignment=VerticalAlignment.Bottom;protectStaleButton.SetResourceReference(StyleProperty,"AuxiliaryAction");protectStaleButton.Click+=(_,_)=>RemoveStale();
        DockPanel.SetDock(protectStaleButton,Dock.Right);bar.Children.Add(protectStaleButton);
        bar.Children.Add(new Border());
        var cards=new StackPanel();Grid.SetRow(cards,2);protectPage.Children.Add(cards);
        BuildMigration(bar,cards);
        protectStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Grid.SetRow(protectStatus,1);protectPage.Children.Add(protectStatus);
        protectReport.SetResourceReference(Border.BackgroundProperty,"CardBackground");protectReport.SetResourceReference(Border.BorderBrushProperty,"CardBorder");
        var reportStack=new StackPanel();reportStack.Children.Add(protectReportText);reportStack.Children.Add(protectFolders);
        var firewall=new Button{Content="Open Windows Defender Firewall",Margin=new Thickness(0,8,0,0),HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(10,4,10,4)};
        firewall.SetResourceReference(StyleProperty,"AuxiliaryAction");AutomationProperties.SetName(firewall,"Open Windows Defender Firewall with Advanced Security");
        firewall.Click+=(_,_)=>{try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mmc.exe","wf.msc"){UseShellExecute=true});}catch(System.ComponentModel.Win32Exception error){protectStatus.Text=error.Message;}};
        reportStack.Children.Add(firewall);protectReport.Child=reportStack;AutomationProperties.SetName(protectReport,"Windows Firewall rules report");
        cards.Children.Insert(0,protectReport);
        protectList.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(protectList,"Protect apps");
        VirtualizingPanel.SetIsVirtualizing(protectList,true);VirtualizingPanel.SetVirtualizationMode(protectList,VirtualizationMode.Recycling);ScrollViewer.SetCanContentScroll(protectList,true);
        var view=new GridView{AllowsColumnReorder=false};
        // NET-37: GlassWire's columns, in its order.
        view.Columns.Add(new GridViewColumn{Header="Apps",CellTemplate=NetworkAppCell(),Width=220});
        view.Columns.Add(new GridViewColumn{Header="In Connections",CellTemplate=PillCell("In"),Width=130});
        view.Columns.Add(new GridViewColumn{Header="Out Connections",CellTemplate=PillCell("Out"),Width=130});
        view.Columns.Add(new GridViewColumn{Header="Version",CellTemplate=VersionCell(),Width=110});
        // NET-42: the owner's "first/last/total seen": First Seen, Last Seen and the Traffic column.
        view.Columns.Add(new GridViewColumn{Header="First Seen",CellTemplate=FirstSeenCell(),Width=130});
        view.Columns.Add(new GridViewColumn{Header="Last Seen",CellTemplate=TextCell("LastSeenText"),Width=120});
        view.Columns.Add(new GridViewColumn{Header="Hosts",CellTemplate=TextCell("HostsText"),Width=170});
        view.Columns.Add(new GridViewColumn{Header="↓",DisplayMemberBinding=new Binding("DownRateText"),Width=70});
        view.Columns.Add(new GridViewColumn{Header="↑",DisplayMemberBinding=new Binding("UpRateText"),Width=70});
        view.Columns.Add(new GridViewColumn{Header="Traffic",CellTemplate=TrafficCell(),Width=150});
        protectList.View=view;Grid.SetRow(protectList,3);protectPage.Children.Add(protectList);
        // NET-42: each row's notices: snooze for 7 days, mute or unmute.
        protectList.ContextMenu=new ContextMenu();
        protectList.ContextMenuOpening+=(_,e)=>
        {
            var item=ItemsControl.ContainerFromElement(protectList,e.OriginalSource as DependencyObject) as ListViewItem;
            if(item?.DataContext is not ProtectRow row){e.Handled=true;return;}
            protectList.SelectedItem=row;protectList.ContextMenu.Items.Clear();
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

    // NET-42: the first-seen date, with a mark and its reason for a new program to review.
    static DataTemplate FirstSeenCell()
    {
        var body=new FrameworkElementFactory(typeof(StackPanel));body.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
        body.SetBinding(FrameworkElement.ToolTipProperty,new Binding("FirstSeenTip"));body.SetBinding(AutomationProperties.NameProperty,new Binding("FirstSeenTip"));
        var mark=new FrameworkElementFactory(typeof(TextBlock));mark.SetValue(TextBlock.TextProperty,"\uE7BA");mark.SetValue(TextBlock.FontFamilyProperty,new FontFamily("Segoe Fluent Icons"));
        mark.SetValue(TextBlock.FontSizeProperty,12d);mark.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,6,0));mark.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        mark.SetResourceReference(TextBlock.ForegroundProperty,"RiskHigh");mark.SetBinding(UIElement.VisibilityProperty,new Binding("ReviewVisibility"));body.AppendChild(mark);
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("FirstSeenText"));
        text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);body.AppendChild(text);
        return new DataTemplate{VisualTree=body};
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
        var track=new Border{Width=36,Height=18,CornerRadius=new CornerRadius(9),BorderThickness=new Thickness(1),VerticalAlignment=VerticalAlignment.Center};
        var knob=new System.Windows.Shapes.Ellipse{Width=12,Height=12,Margin=new Thickness(2,0,2,0),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=protectOn?HorizontalAlignment.Right:HorizontalAlignment.Left};
        if(protectOn){track.SetResourceReference(Border.BackgroundProperty,"NetworkAllowed");track.SetResourceReference(Border.BorderBrushProperty,"NetworkAllowed");knob.Fill=Brushes.White;}
        else{track.Background=Brushes.Transparent;track.SetResourceReference(Border.BorderBrushProperty,"Muted");knob.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Muted");}
        track.Child=knob;
        var label=new TextBlock{Text=protectOn?"ON":"OFF",FontSize=12,FontWeight=FontWeights.SemiBold,Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        label.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        var row=new StackPanel{Orientation=Orientation.Horizontal};row.Children.Add(track);row.Children.Add(label);
        protectSwitch.Content=row;protectSwitch.Tag=protectOn?"on":null;
        string name=protectOn?"Turn Pathweft Protect off":"Turn Pathweft Protect on";AutomationProperties.SetName(protectSwitch,name);protectSwitch.ToolTip=name+" (all of Pathweft's block rules, without forgetting them)";
    }

    static DataTemplate TrafficCell()
    {
        var stack=new FrameworkElementFactory(typeof(StackPanel));stack.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
        var bar=new FrameworkElementFactory(typeof(Border));bar.SetValue(FrameworkElement.HeightProperty,6d);bar.SetValue(Border.CornerRadiusProperty,new CornerRadius(3));
        bar.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);bar.SetResourceReference(Border.BackgroundProperty,"Accent");bar.SetBinding(FrameworkElement.WidthProperty,new Binding("TrafficWidth"));
        stack.AppendChild(bar);
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("TrafficText"));text.SetValue(FrameworkElement.MarginProperty,new Thickness(6,0,0,0));
        stack.AppendChild(text);
        return new DataTemplate{VisualTree=stack};
    }

    // NET-37: GlassWire's In or Out pill in Pathweft's palette: a filled rectangle tinted Allowed
    // (green) or Blocked (red), light text and a chevron; a click toggles.
    DataTemplate PillCell(string dir)
    {
        var template=new ControlTemplate(typeof(Button));
        var root=new FrameworkElementFactory(typeof(Grid));
        var tint=new FrameworkElementFactory(typeof(Border));tint.SetValue(Border.CornerRadiusProperty,new CornerRadius(3));tint.SetValue(UIElement.OpacityProperty,.28);
        tint.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BorderBrushProperty));root.AppendChild(tint);
        var edge=new FrameworkElementFactory(typeof(Border));edge.SetValue(Border.CornerRadiusProperty,new CornerRadius(3));edge.SetValue(Border.BorderThicknessProperty,new TemplateBindingExtension(Control.BorderThicknessProperty));
        edge.SetValue(Border.BorderBrushProperty,new TemplateBindingExtension(Control.BorderBrushProperty));edge.SetValue(Border.PaddingProperty,new Thickness(10,3,8,4));
        var line=new FrameworkElementFactory(typeof(DockPanel));
        var chevron=new FrameworkElementFactory(typeof(TextBlock));chevron.SetValue(TextBlock.TextProperty,"");chevron.SetValue(TextBlock.FontFamilyProperty,new FontFamily("Segoe Fluent Icons"));
        chevron.SetValue(TextBlock.FontSizeProperty,9d);chevron.SetValue(FrameworkElement.MarginProperty,new Thickness(8,0,0,0));chevron.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        chevron.SetValue(DockPanel.DockProperty,Dock.Right);line.AppendChild(chevron);
        var content=new FrameworkElementFactory(typeof(ContentPresenter));content.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);line.AppendChild(content);
        edge.AppendChild(line);root.AppendChild(edge);template.VisualTree=root;
        var disabled=new Trigger{Property=UIElement.IsEnabledProperty,Value=false};disabled.Setters.Add(new Setter(UIElement.OpacityProperty,.45));template.Triggers.Add(disabled);
        var focus=new Trigger{Property=UIElement.IsKeyboardFocusedProperty,Value=true};focus.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(2)));template.Triggers.Add(focus);
        var style=new Style(typeof(Button));
        style.Setters.Add(new Setter(Control.TemplateProperty,template));style.Setters.Add(new Setter(Control.FontSizeProperty,12d));style.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.CursorProperty,System.Windows.Input.Cursors.Hand));style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty,104d));
        style.Setters.Add(new Setter(Control.BorderBrushProperty,new DynamicResourceExtension("NetworkAllowed")));style.Setters.Add(new Setter(Control.ForegroundProperty,new DynamicResourceExtension("Palette.E8EEF6")));
        var blocked=new Trigger{Property=FrameworkElement.TagProperty,Value="blocked"};
        blocked.Setters.Add(new Setter(Control.BorderBrushProperty,new DynamicResourceExtension("RiskHigh")));
        style.Triggers.Add(blocked);
        var fixedState=new Trigger{Property=FrameworkElement.TagProperty,Value="fixed"};
        fixedState.Setters.Add(new Setter(Control.BorderBrushProperty,new DynamicResourceExtension("Muted")));fixedState.Setters.Add(new Setter(Control.ForegroundProperty,new DynamicResourceExtension("Muted")));
        style.Triggers.Add(fixedState);
        var button=new FrameworkElementFactory(typeof(Button));
        button.SetValue(StyleProperty,style);button.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);
        button.SetBinding(ContentControl.ContentProperty,new Binding(dir+"Text"));button.SetBinding(FrameworkElement.TagProperty,new Binding(dir+"State"));
        button.SetBinding(FrameworkElement.ToolTipProperty,new Binding(dir+"Tip"));button.SetBinding(AutomationProperties.NameProperty,new Binding(dir+"Name"));
        button.SetBinding(UIElement.IsEnabledProperty,new Binding("Changeable"));
        button.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler((sender,_)=>{if((sender as FrameworkElement)?.DataContext is ProtectRow row)ToggleProtect(row,dir.ToLowerInvariant());}));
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
            var apps=await networkClient.RequestAsync("apps",null,token);
            if(token.IsCancellationRequested)return;
            if(apps==null){protectRows=[];protectLoaded=false;ShowProtect();RefreshProtectCard();protectStatus.Text=(networkClient.LastError??"The network monitor service is not running.")+" Protect needs the Pathweft network monitor service installed with Pathweft.";return;}
            var rules=await networkClient.RequestAsync("protect_list",null,token);
            var usage=await networkClient.RequestAsync("usage",new{start=f,end=t},token);
            JsonElement? hosts=null;
            try{hosts=await networkClient.RequestAsync("app_hosts",new{start=f,end=t},token);}catch(InvalidOperationException){}
            var firewall=await Task.Run(()=>FirewallState.Source(),token);
            if(token.IsCancellationRequested)return;
            protectFirewall=firewall;
            protectOn=rules is {} r&&r.TryGetProperty("on",out var on)?on.ValueKind!=JsonValueKind.False:true;
            var ruleList=rules is {} rl&&rl.TryGetProperty("rules",out var rr)&&rr.ValueKind==JsonValueKind.Array
                ?rr.EnumerateArray().Select(x=>(App:NetworkTraffic.Long(x,"app"),Dir:x.GetProperty("dir").GetString(),Path:x.TryGetProperty("path",out var p)?p.GetString():"",Present:x.TryGetProperty("present",out var pr)&&pr.ValueKind==JsonValueKind.True)).ToArray()
                :[];
            var extra=rules is {} el&&el.TryGetProperty("extra",out var ee)&&ee.ValueKind==JsonValueKind.Array
                ?ee.EnumerateArray().Select(x=>(Path:x.GetProperty("path").GetString(),Dir:x.GetProperty("dir").GetString(),Rule:new ProtectExtra(x.GetProperty("rule").GetString(),x.GetProperty("origin").GetString(),x.GetProperty("action").GetString(),(int)NetworkTraffic.Long(x,"profiles")))).ToArray()
                :[];
            var traffic=usage is {} u?NetworkAppRow.ParseUsage(u).ToDictionary(x=>x.App):new();
            var hostInfo=new Dictionary<long,(long Hosts,string Top)>();
            if(hosts is {} h&&h.TryGetProperty("apps",out var ha)&&ha.ValueKind==JsonValueKind.Array)
                foreach(var x in ha.EnumerateArray())hostInfo[NetworkTraffic.Long(x,"app")]=(NetworkTraffic.Long(x,"hosts"),x.TryGetProperty("top",out var top)?top.GetString():"");
            var live=networkLive.ToDictionary(x=>x.App);
            var identities=apps.Value.TryGetProperty("apps",out var list)&&list.ValueKind==JsonValueKind.Array?list.EnumerateArray().ToArray():[];
            string Text(JsonElement a,string name)=>a.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
            // One row per program path (identities of one path over time), else per identity.
            var rows=identities.Where(a=>Text(a,"kind")!="tunnel").GroupBy(a=>Text(a,"path")?.ToLowerInvariant()??"id:"+NetworkTraffic.Long(a,"id")).Select(g=>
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
                    Refusal=why,On=protectOn,
                    InRules=mine.Where(x=>x.Dir=="in").Select(x=>(x.App,x.Present)).ToArray(),OutRules=mine.Where(x=>x.Dir=="out").Select(x=>(x.App,x.Present)).ToArray(),
                    InForeign=path==null?[]:firewall.ForeignBlocks(path,"in"),OutForeign=path==null?[]:firewall.ForeignBlocks(path,"out"),CurrentProfiles=firewall.CurrentProfiles,
                    InDefault=path!=null&&firewall.DefaultBlocks(path,"in"),OutDefault=path!=null&&firewall.DefaultBlocks(path,"out"),
                    InExtra=kept.Where(x=>x.Dir=="in").Select(x=>x.Rule).ToArray(),OutExtra=kept.Where(x=>x.Dir=="out").Select(x=>x.Rule).ToArray()
                };
            }).ToArray();
            long most=Math.Max(1,rows.Length==0?1:rows.Max(x=>x.Down+x.Up));
            foreach(var row in rows)row.TrafficWidth=Math.Max(row.Down+row.Up>0?2:0,80d*(row.Down+row.Up)/most);
            protectRows=rows;
            ShowProtect();
            protectStale=ruleList.Where(x=>!string.IsNullOrEmpty(x.Path)&&!FirewallState.Exists(x.Path)).Select(x=>(x.App,x.Dir)).ToArray();
            protectStaleButton.Content=$"Remove {protectStale.Length} stale rule{(protectStale.Length==1?"":"s")}";protectStaleButton.Visibility=protectStale.Length>0?Visibility.Visible:Visibility.Collapsed;
            protectStaleButton.ToolTip="Pathweft rules for programs that are no longer on disk (old versions, uninstalled apps)";AutomationProperties.SetName(protectStaleButton,(string)protectStaleButton.Content);
            protectReportText.Text=(firewall.Error!=null?firewall.Error+"\n":"")+firewall.Report().Text(protectStale.Length);
            await LoadMigrationAsync(rules,token);
            if(token.IsCancellationRequested)return;
            int blocked=rows.Count(x=>x.InBlocked||x.OutBlocked),missing=rows.Sum(x=>x.InRules.Concat(x.OutRules).Count(y=>!y.Present));
            protectStatus.Text=(protectOn?"Protect is on":"Protect is off: block rules are kept but disabled")+$" · {blocked} app{(blocked==1?"":"s")} with blocks"
                +(missing>0?$" · {missing} rule{(missing==1?" is":"s are")} missing from Windows Firewall (click Blocked, then block again to recreate)":"")
                +(protectStale.Length>0?$" · {protectStale.Length} stale Pathweft rule{(protectStale.Length==1?"":"s")}":"")
                +(firewall.Error!=null?" · "+firewall.Error:"")
                +" · The state includes every enabled Windows Firewall block rule; Rules shows the report";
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
        // NET-42: a new program to review (NET-11) is marked in First Seen unless its notices are muted or snoozed.
        var state=networkDigestState;var now=DateTimeOffset.UtcNow;
        var review=networkDigest.Where(i=>i.Reason!=null&&state?.Quiet(i.App.Target,now)!=true).GroupBy(i=>i.App.Id).ToDictionary(g=>g.Key,g=>g.First().Reason);
        foreach(var row in protectRows)row.Review=row.Ids.Select(i=>review.TryGetValue(i,out var why)?why:null).FirstOrDefault(x=>x!=null);
        // NET-37: GlassWire's order, the apps with the most hosts first.
        protectList.ItemsSource=rows.OrderByDescending(r=>r.Hosts).ThenByDescending(r=>r.Down+r.Up).ThenBy(r=>r.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    void ToggleProtect(ProtectRow row,string dir)
    {
        if(protectBusy||row.Refusal!=null)return;
        // Blocked only by Windows Firewall's default: Pathweft adds block rules, never allow rules.
        if(dir=="in"?row.InDefaultOnly:row.OutDefaultOnly)
        {
            protectStatus.Text=$"{row.Name}: {(dir=="in"?"incoming":"outgoing")} traffic is blocked by Windows Firewall's default on this network. Pathweft only adds block rules; allow it in Windows Defender Firewall.";
            return;
        }
        protectChange=ToggleProtectAsync(row,dir);
    }

    async Task ToggleProtectAsync(ProtectRow row,string dir)
    {
        protectBusy=true;protectList.IsEnabled=false;
        try
        {
            var existing=dir=="in"?row.InRules:row.OutRules;var foreign=dir=="in"?row.InForeign:row.OutForeign;
            bool block=existing.Length==0;string traffic=dir=="in"?"incoming":"outgoing";
            var kept=(dir=="in"?row.InExtra:row.OutExtra).Where(x=>x.Block).ToArray();
            if(block&&kept.Length>0)
            {
                foreach(var rule in kept.Where(x=>x.Migration))await networkClient.RequestAsync("protect_rule_remove",new{rule=rule.Rule},CancellationToken.None);
                protectStatus.Text=kept.All(x=>x.Migration)?$"{row.Name}: the {traffic} block kept from GlassWire removed."
                    :$"{row.Name}: {traffic} traffic is blocked by a folder block; remove the folder in Rules to allow it.";
            }
            else if(block)await networkClient.RequestAsync("protect_set",new{app=row.Id,dir,block=true},CancellationToken.None);
            else foreach(var (app,_) in existing)await networkClient.RequestAsync("protect_set",new{app,dir,block=false},CancellationToken.None);
            if(!block||kept.Length==0)protectStatus.Text=block&&foreign.Length>0?$"{row.Name}: {traffic} traffic now also blocked by Pathweft, so it stays blocked if \"{foreign[0].Name}\" is removed."
                :!block&&foreign.Length>0?$"{row.Name}: Pathweft's {traffic} block removed; \"{foreign[0].Name}\" ({FirewallState.GroupOf(foreign[0])}) still blocks it. Change that rule in Windows Defender Firewall."
                :$"{row.Name}: {traffic} traffic {(block?"blocked":"allowed")}.";
        }
        catch(InvalidOperationException error){protectStatus.Text=$"{row.Name}: {error.Message}";return;}
        finally{protectBusy=false;protectList.IsEnabled=true;}
        await ReloadProtectKeepingStatus();
    }

    void RemoveStale()
    {
        if(protectBusy||protectStale.Length==0)return;
        protectChange=RemoveStaleAsync();
    }

    async Task RemoveStaleAsync()
    {
        protectBusy=true;protectStaleButton.IsEnabled=false;int removed=0;
        try
        {
            foreach(var (app,dir) in protectStale){await networkClient.RequestAsync("protect_set",new{app,dir,block=false},CancellationToken.None);removed++;}
            protectStatus.Text=$"Removed {removed} stale Pathweft rule{(removed==1?"":"s")}.";
        }
        catch(InvalidOperationException error){protectStatus.Text=$"Removed {removed}; "+error.Message;}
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
            protectStatus.Text=answer==null?(networkClient.LastError??"The network monitor service is not running."):$"Protect turned {(protectOn?"off":"on")}"+(failures>0?$"; {failures} rule{(failures==1?"":"s")} could not be changed":"")+".";
        }
        catch(InvalidOperationException error){protectStatus.Text=error.Message;return;}
        finally{protectBusy=false;protectSwitch.IsEnabled=true;}
        await ReloadProtectKeepingStatus();
    }

    async Task ReloadProtectKeepingStatus()
    {
        string said=protectStatus.Text;
        protectCancel?.Cancel();var cancel=protectCancel=new CancellationTokenSource();
        await (protectLoad=LoadProtectAsync(cancel.Token));
        protectStatus.Text=said+" "+protectStatus.Text;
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
    public string FirstSeenText=>FirstSeen?.ToLocalTime().ToString("g")??"";
    public string LastSeenText=>LastSeen?.ToLocalTime().ToString("g")??"";
    public Visibility ReviewVisibility=>Review==null?Visibility.Collapsed:Visibility.Visible;
    public string FirstSeenTip=>Review==null?(FirstSeen==null?"":"First seen "+FirstSeenText):$"To review: {Review}. First seen {FirstSeenText}. Nothing was blocked.";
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
    public double TrafficWidth{get;set;}
    public bool Changeable=>Refusal==null;
    public bool InBlocked=>InRules.Length>0||InForeign.Length>0||InExtra.Any(x=>x.Block);
    public bool OutBlocked=>OutRules.Length>0||OutForeign.Length>0||OutExtra.Any(x=>x.Block);
    public bool InDefaultOnly=>!InBlocked&&InDefault;
    public bool OutDefaultOnly=>!OutBlocked&&OutDefault;
    public string InText=>Text(InRules,InForeign,InExtra,InDefault);
    public string OutText=>Text(OutRules,OutForeign,OutExtra,OutDefault);
    // Pathweft's own rule blocks on every network; another rule, or one kept from GlassWire, may block on some networks only.
    static string Text((long App,bool Present)[] own,FirewallRule[] foreign,ProtectExtra[] extra,bool byDefault)
    {
        if(own.Length>0)return "Blocked";
        var kept=extra.Where(x=>x.Block).ToArray();
        if(foreign.Length==0&&kept.Length==0)return byDefault?"Blocked":"Allowed";
        int mask=foreign.Aggregate(kept.Aggregate(0,(m,x)=>m|(x.Profiles==0?FirewallRule.All:x.Profiles&FirewallRule.All)),(m,r)=>m|r.ProfileMask);
        return mask==FirewallRule.All?"Blocked":"Blocked: "+FirewallState.ProfileText(mask);
    }
    public string InState=>Refusal!=null?"fixed":InBlocked||InDefault?"blocked":"allowed";
    public string OutState=>Refusal!=null?"fixed":OutBlocked||OutDefault?"blocked":"allowed";
    public string InName=>$"{Name} incoming: {InText}";
    public string OutName=>$"{Name} outgoing: {OutText}";
    public string InTip=>Full(InRules,InForeign,InExtra,"incoming",InDefaultOnly);
    public string OutTip=>Full(OutRules,OutForeign,OutExtra,"outgoing",OutDefaultOnly);
    string Full((long App,bool Present)[] rules,FirewallRule[] foreign,ProtectExtra[] extra,string dir,bool defaultOnly)=>
        Refusal==null&&defaultOnly?$"Blocked by Windows Firewall's default for {dir} traffic on this network: no enabled rule allows this program. Pathweft only adds block rules."
        :Refusal==null&&rules.Length==0&&foreign.Length==0&&extra.Any(x=>x.Block)?"Blocked."+Kept(extra,dir):Tip(rules,foreign,dir)+Kept(extra,dir);
    static string Kept(ProtectExtra[] extra,string dir)
    {
        string text="";
        foreach(var x in extra)
            text+=x.Migration?$" Pathweft keeps GlassWire's {dir} {x.Action} ({FirewallState.ProfileText(x.Profiles)}) as its rule \"{x.Rule}\"."+(x.Block?" Click Blocked to remove it.":"")
                :$" Blocked by Pathweft's folder block (\"{x.Rule}\"); remove the folder in Rules to allow it.";
        return text;
    }
    string Tip((long App,bool Present)[] rules,FirewallRule[] foreign,string dir)
    {
        string others=string.Join("; ",foreign.Take(4).Select(r=>$"\"{r.Name}\" ({FirewallState.GroupOf(r)}{(r.Locked?", Group Policy, locked":"")}; {FirewallState.ProfileText(r.ProfileMask)}{((r.ProfileMask&CurrentProfiles)==0?", not on the current network":"")})"))
            +(foreign.Length>4?$"; {foreign.Length-4} more":"");
        string by=foreign.Length==0?"":$" Also blocked by rules not created by Pathweft: {others}.";
        if(Refusal!=null)return "Cannot be blocked. "+Refusal+by;
        if(rules.Length==0&&foreign.Length==0)return $"Allowed: no enabled Windows Firewall rule blocks {dir} traffic of this program. Click to block.";
        if(rules.Length==0)return $"Blocked by rules not created by Pathweft: {others}. Pathweft does not change them (use Windows Defender Firewall). Click to block it in Pathweft too, so it stays blocked if those rules are removed.";
        return $"Blocked: Pathweft's Windows Firewall rule blocks {dir} traffic of {Path}"+(On?"":" (Protect is off, so the rule is disabled)")
            +(rules.Any(r=>!r.Present)?". The rule is missing from Windows Firewall":"")+"."+by+" Click to remove Pathweft's block.";
    }
    public string PublisherText=>Version==null?Publisher:$"{Publisher} · {Version}";
    public string VersionText=>Version??"";
    public string HostsText=>Hosts==0?"":Hosts==1?TopHost:$"{TopHost}  +{Hosts-1:N0} more";
    public string DownRateText=>DownRate>0?MainWindow.Fmt((long)DownRate)+"/s":"";
    public string UpRateText=>UpRate>0?MainWindow.Fmt((long)UpRate)+"/s":"";
    public string TrafficText=>Down+Up==0?"":MainWindow.Fmt(Down+Up);
}
