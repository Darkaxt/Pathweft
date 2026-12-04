using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace FileExplorer;

// NET-19: Protect, GlassWire's per-app firewall table in Pathweft's style. Every app
// the service knows, with In and Out pills (Allowed or Blocked; a click toggles),
// publisher and version, the top host over the last 24 hours, current rates and a
// traffic bar. A block is a Windows Firewall rule the network service creates for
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
    bool protectOn=true,protectBusy;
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
#endif

    void BuildProtect()
    {
        protectPage.RowDefinitions.Add(new(){Height=GridLength.Auto});protectPage.RowDefinitions.Add(new(){Height=GridLength.Auto});protectPage.RowDefinitions.Add(new(){Height=GridLength.Auto});protectPage.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        var bar=new DockPanel();protectPage.Children.Add(bar);
        NetworkToggle(protectSwitch,"Protect: on","Turn Pathweft Protect off");protectSwitch.Click+=(_,_)=>SwitchProtect();
        DockPanel.SetDock(protectSwitch,Dock.Left);bar.Children.Add(protectSwitch);
        var mode=new ComboBox{ItemsSource=new[]{"Mode: Click to Block"},SelectedIndex=0,MinHeight=32,Margin=new(0,0,6,6),ToolTip="Click an app's In or Out to block or allow it. Other modes are planned."};
        mode.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(mode,"Protect mode");DockPanel.SetDock(mode,Dock.Left);bar.Children.Add(mode);
        var refresh=Action("",()=>{networkClient.ForgetAbsence();LoadProtect();});refresh.FontFamily=new("Segoe Fluent Icons");refresh.FontSize=13;refresh.Width=refresh.MinWidth=32;refresh.Padding=new Thickness(0);refresh.Margin=new Thickness(0,0,0,6);
        AutomationProperties.SetName(refresh,"Refresh Protect");refresh.ToolTip="Refresh Protect";DockPanel.SetDock(refresh,Dock.Right);bar.Children.Add(refresh);
        NetworkToggle(protectRulesButton,"Rules","Show the Windows Firewall rules report","\ue9d9");protectRulesButton.Margin=new Thickness(0,0,6,6);
        protectRulesButton.Click+=(_,_)=>{protectReport.Visibility=protectReport.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;protectRulesButton.Tag=protectReport.Visibility==Visibility.Visible?"on":null;};
        DockPanel.SetDock(protectRulesButton,Dock.Right);bar.Children.Add(protectRulesButton);
        protectStaleButton.Visibility=Visibility.Collapsed;protectStaleButton.Margin=new Thickness(0,0,6,6);protectStaleButton.MinHeight=32;protectStaleButton.Padding=new Thickness(10,0,10,0);
        protectStaleButton.SetResourceReference(StyleProperty,"AuxiliaryAction");protectStaleButton.Click+=(_,_)=>RemoveStale();
        DockPanel.SetDock(protectStaleButton,Dock.Right);bar.Children.Add(protectStaleButton);
        protectFilter.ItemsSource=new[]{"All apps","Active apps","Blocked apps"};protectFilter.SelectedIndex=1;protectFilter.MinHeight=32;protectFilter.Margin=new Thickness(0,0,6,6);
        protectFilter.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(protectFilter,"Filter apps");protectFilter.ToolTip="Active apps: traffic in the last 24 hours";
        protectFilter.SelectionChanged+=(_,_)=>ShowProtect();DockPanel.SetDock(protectFilter,Dock.Right);bar.Children.Add(protectFilter);
        protectSearch.SetResourceReference(StyleProperty,"PerformanceFilter");protectSearch.Tag="Search apps";protectSearch.Margin=new Thickness(0,0,6,6);protectSearch.HorizontalAlignment=HorizontalAlignment.Right;
        AutomationProperties.SetName(protectSearch,"Search Protect apps");protectSearch.TextChanged+=(_,_)=>ShowProtect();bar.Children.Add(protectSearch);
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
        view.Columns.Add(new GridViewColumn{Header="App",CellTemplate=NetworkAppCell(),Width=200});
        view.Columns.Add(new GridViewColumn{Header="In",CellTemplate=PillCell("In"),Width=116});
        view.Columns.Add(new GridViewColumn{Header="Out",CellTemplate=PillCell("Out"),Width=116});
        view.Columns.Add(new GridViewColumn{Header="Publisher · version",CellTemplate=TextCell("PublisherText"),Width=170});
        view.Columns.Add(new GridViewColumn{Header="Hosts (24 h)",CellTemplate=TextCell("HostsText"),Width=170});
        view.Columns.Add(new GridViewColumn{Header="↓",DisplayMemberBinding=new Binding("DownRateText"),Width=70});
        view.Columns.Add(new GridViewColumn{Header="↑",DisplayMemberBinding=new Binding("UpRateText"),Width=70});
        view.Columns.Add(new GridViewColumn{Header="Traffic (24 h)",CellTemplate=TrafficCell(),Width=150});
        protectList.View=view;Grid.SetRow(protectList,3);protectPage.Children.Add(protectList);
    }

    static DataTemplate TextCell(string property)
    {
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding(property));text.SetBinding(FrameworkElement.ToolTipProperty,new Binding(property));
        text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        return new DataTemplate{VisualTree=text};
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

    // The In or Out pill: Allowed (green) or Blocked (red), a tinted rounded button; a click toggles.
    DataTemplate PillCell(string dir)
    {
        var template=new ControlTemplate(typeof(Button));
        var root=new FrameworkElementFactory(typeof(Grid));
        var tint=new FrameworkElementFactory(typeof(Border));tint.SetValue(Border.CornerRadiusProperty,new CornerRadius(10));tint.SetValue(UIElement.OpacityProperty,.18);
        tint.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BorderBrushProperty));root.AppendChild(tint);
        var edge=new FrameworkElementFactory(typeof(Border));edge.SetValue(Border.CornerRadiusProperty,new CornerRadius(10));edge.SetValue(Border.BorderThicknessProperty,new Thickness(1));
        edge.SetValue(Border.BorderBrushProperty,new TemplateBindingExtension(Control.BorderBrushProperty));edge.SetValue(Border.PaddingProperty,new Thickness(10,1,10,2));
        var content=new FrameworkElementFactory(typeof(ContentPresenter));content.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        edge.AppendChild(content);root.AppendChild(edge);template.VisualTree=root;
        var disabled=new Trigger{Property=UIElement.IsEnabledProperty,Value=false};disabled.Setters.Add(new Setter(UIElement.OpacityProperty,.45));template.Triggers.Add(disabled);
        var focus=new Trigger{Property=UIElement.IsKeyboardFocusedProperty,Value=true};focus.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(2)));template.Triggers.Add(focus);
        var style=new Style(typeof(Button));
        style.Setters.Add(new Setter(Control.TemplateProperty,template));style.Setters.Add(new Setter(Control.FontSizeProperty,11d));style.Setters.Add(new Setter(Control.FontWeightProperty,FontWeights.SemiBold));
        style.Setters.Add(new Setter(FrameworkElement.CursorProperty,System.Windows.Input.Cursors.Hand));style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty,74d));
        style.Setters.Add(new Setter(Control.BorderBrushProperty,new DynamicResourceExtension("NetworkAllowed")));style.Setters.Add(new Setter(Control.ForegroundProperty,new DynamicResourceExtension("NetworkAllowed")));
        var blocked=new Trigger{Property=FrameworkElement.TagProperty,Value="blocked"};
        blocked.Setters.Add(new Setter(Control.BorderBrushProperty,new DynamicResourceExtension("RiskHigh")));blocked.Setters.Add(new Setter(Control.ForegroundProperty,new DynamicResourceExtension("RiskHigh")));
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
        if(disposed||selected!=Network||networkTab!=1)return;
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
            if(apps==null){protectRows=[];ShowProtect();protectStatus.Text=(networkClient.LastError??"The network monitor service is not running.")+" Protect needs the Pathweft network monitor service installed with Pathweft.";return;}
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
                return new ProtectRow
                {
                    Id=NetworkTraffic.Long(newest,"id"),Ids=ids,Name=Text(newest,"name")??"?",Path=path,Kind=kind,Icon=Thumbnails.AppIcon(path),
                    Publisher=Text(newest,"publisher")??(newest.TryGetProperty("signed",out var s)&&s.ValueKind==JsonValueKind.True?"Signed":"Unsigned"),Version=Text(newest,"version"),
                    Down=down,Up=up,DownRate=downRate,UpRate=upRate,Hosts=hostList.Sum(x=>x.Hosts),TopHost=hostList.OrderByDescending(x=>x.Hosts).Select(x=>x.Top).FirstOrDefault(),
                    Refusal=why,On=protectOn,
                    InRules=mine.Where(x=>x.Dir=="in").Select(x=>(x.App,x.Present)).ToArray(),OutRules=mine.Where(x=>x.Dir=="out").Select(x=>(x.App,x.Present)).ToArray(),
                    InForeign=path==null?[]:firewall.ForeignBlocks(path,"in"),OutForeign=path==null?[]:firewall.ForeignBlocks(path,"out"),CurrentProfiles=firewall.CurrentProfiles,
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
            protectSwitch.Content=protectOn?"Protect: on":"Protect: off";protectSwitch.Tag=protectOn?"on":null;
            string name=protectOn?"Turn Pathweft Protect off":"Turn Pathweft Protect on";AutomationProperties.SetName(protectSwitch,name);protectSwitch.ToolTip=name+" (all of Pathweft's block rules, without forgetting them)";
        }
        catch(InvalidOperationException error)when(!token.IsCancellationRequested){protectStatus.Text=error.Message;}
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
            _=>rows
        };
        protectList.ItemsSource=rows.OrderByDescending(r=>r.InBlocked||r.OutBlocked).ThenByDescending(r=>r.Down+r.Up).ThenBy(r=>r.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    void ToggleProtect(ProtectRow row,string dir)
    {
        if(protectBusy||row.Refusal!=null)return;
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
    public string Refusal{get;init;}
    public bool On{get;init;}
    public (long App,bool Present)[] InRules{get;init;}=[];
    public (long App,bool Present)[] OutRules{get;init;}=[];
    public FirewallRule[] InForeign{get;init;}=[];
    public FirewallRule[] OutForeign{get;init;}=[];
    public ProtectExtra[] InExtra{get;init;}=[];
    public ProtectExtra[] OutExtra{get;init;}=[];
    public int CurrentProfiles{get;init;}=FirewallRule.All;
    public double TrafficWidth{get;set;}
    public bool Changeable=>Refusal==null;
    public bool InBlocked=>InRules.Length>0||InForeign.Length>0||InExtra.Any(x=>x.Block);
    public bool OutBlocked=>OutRules.Length>0||OutForeign.Length>0||OutExtra.Any(x=>x.Block);
    public string InText=>Text(InRules,InForeign,InExtra);
    public string OutText=>Text(OutRules,OutForeign,OutExtra);
    // Pathweft's own rule blocks on every network; another rule, or one kept from GlassWire, may block on some networks only.
    static string Text((long App,bool Present)[] own,FirewallRule[] foreign,ProtectExtra[] extra)
    {
        if(own.Length>0)return "Blocked";
        var kept=extra.Where(x=>x.Block).ToArray();
        if(foreign.Length==0&&kept.Length==0)return "Allowed";
        int mask=foreign.Aggregate(kept.Aggregate(0,(m,x)=>m|(x.Profiles==0?FirewallRule.All:x.Profiles&FirewallRule.All)),(m,r)=>m|r.ProfileMask);
        return mask==FirewallRule.All?"Blocked":"Blocked: "+FirewallState.ProfileText(mask);
    }
    public string InState=>Refusal!=null?"fixed":InBlocked?"blocked":"allowed";
    public string OutState=>Refusal!=null?"fixed":OutBlocked?"blocked":"allowed";
    public string InName=>$"{Name} incoming: {InText}";
    public string OutName=>$"{Name} outgoing: {OutText}";
    public string InTip=>Full(InRules,InForeign,InExtra,"incoming");
    public string OutTip=>Full(OutRules,OutForeign,OutExtra,"outgoing");
    string Full((long App,bool Present)[] rules,FirewallRule[] foreign,ProtectExtra[] extra,string dir)=>
        Refusal==null&&rules.Length==0&&foreign.Length==0&&extra.Any(x=>x.Block)?"Blocked."+Kept(extra,dir):Tip(rules,foreign,dir)+Kept(extra,dir);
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
    public string HostsText=>Hosts==0?"":Hosts==1?TopHost:$"{TopHost}  +{Hosts-1:N0} more";
    public string DownRateText=>DownRate>0?MainWindow.Fmt((long)DownRate)+"/s":"";
    public string UpRateText=>UpRate>0?MainWindow.Fmt((long)UpRate)+"/s":"";
    public string TrafficText=>Down+Up==0?"":MainWindow.Fmt(Down+Up);
}
