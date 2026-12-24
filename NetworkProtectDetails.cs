using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace FileExplorer;

// NET-66 (owner on 1.1.165: GlassWire is gone, "for the expanded app row you can use your guts on what could be
// useful"): a click on a Protect row opens it below itself: the program (path, publisher, version, first and last
// seen, Open file location, Show in Traffic Monitor), what its firewall state comes from in each direction, and its
// hosts of the last 24 hours with All hosts. A second click on the row closes it; the In and Out pills keep toggling
// without opening it. The open row stays open across Protect's refreshes.
internal sealed partial class PerformancePanel
{
    long? protectExpanded;bool protectRefreshing;
    readonly Dictionary<long,(DateTimeOffset At,NetworkHostRow[] Hosts)> protectHostCache=new();

    void SetupProtectDetails()
    {
        protectList.Tag=this;protectList.ItemContainerStyle=ProtectRowStyle();
        protectList.SelectionChanged+=(_,_)=>{if(!protectRefreshing)protectExpanded=(protectList.SelectedItem as ProtectRow)?.Id;};
        protectList.PreviewMouseLeftButtonDown+=(_,e)=>
        {
            var source=e.OriginalSource as DependencyObject;
            if(ItemsControl.ContainerFromElement(protectList,source) is not ListViewItem {IsSelected:true} item)return;
            for(var d=source;d!=null&&d!=item;d=d is Visual or System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(d):LogicalTreeHelper.GetParent(d))
                if(d is ProtectRowDetails or ButtonBase or TextBoxBase)return;
            item.IsSelected=false;e.Handled=true;
        };
    }

    // Called by ShowProtect around its new ItemsSource: the open row is found again by its app.
    void RestoreProtectExpanded(ProtectRow[] shown)
    {
        protectRefreshing=false;
        if(protectExpanded is {} id&&shown.FirstOrDefault(r=>r.Id==id) is {} row)protectList.SelectedItem=row;
    }

    Style ProtectRowStyle()
    {
        var template=new ControlTemplate(typeof(ListViewItem));
        var root=new FrameworkElementFactory(typeof(StackPanel));
        var bd=new FrameworkElementFactory(typeof(Border),"Bd");bd.SetValue(Border.BackgroundProperty,Brushes.Transparent);bd.SetValue(Border.CornerRadiusProperty,new CornerRadius(2));
        bd.SetValue(Border.PaddingProperty,new TemplateBindingExtension(Control.PaddingProperty));
        var row=new FrameworkElementFactory(typeof(GridViewRowPresenter));
        row.SetValue(GridViewRowPresenter.ColumnsProperty,new TemplateBindingExtension(GridView.ColumnCollectionProperty));
        row.SetValue(GridViewRowPresenter.ContentProperty,new TemplateBindingExtension(ContentControl.ContentProperty));
        bd.AppendChild(row);root.AppendChild(bd);
        var details=new FrameworkElementFactory(typeof(ProtectRowDetails),"Details");details.SetValue(VisibilityProperty,Visibility.Collapsed);
        root.AppendChild(details);
        template.VisualTree=root;
        var over=new Trigger{Property=IsMouseOverProperty,Value=true};over.Setters.Add(new Setter(Border.BackgroundProperty,new DynamicResourceExtension("Palette.10FFFFFF"),"Bd"));template.Triggers.Add(over);
        var open=new Trigger{Property=ListBoxItem.IsSelectedProperty,Value=true};
        open.Setters.Add(new Setter(Border.BackgroundProperty,new DynamicResourceExtension("AccentSelect"),"Bd"));
        open.Setters.Add(new Setter(TextElement.ForegroundProperty,new DynamicResourceExtension("AccentSelectText"),"Bd"));
        open.Setters.Add(new Setter(VisibilityProperty,Visibility.Visible,"Details"));template.Triggers.Add(open);
        var style=new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(Control.TemplateProperty,template));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.PaddingProperty,new DynamicResourceExtension("RowPad")));
        style.Setters.Add(new Setter(Control.ForegroundProperty,new DynamicResourceExtension("Palette.E8EEF6")));
        style.Setters.Add(new Setter(AutomationProperties.NameProperty,new System.Windows.Data.Binding("Name")));
        return style;
    }

    // The app's hosts over the last 24 hours, one row per address with its ports, on Protect's own connection;
    // kept for a minute so Protect's refreshes do not ask again.
    internal async Task<NetworkHostRow[]> ProtectHostsAsync(ProtectRow row)
    {
        var now=DateTimeOffset.UtcNow;
        if(protectHostCache.TryGetValue(row.Id,out var kept)&&now-kept.At<TimeSpan.FromMinutes(1))return kept.Hosts;
        long t=now.ToUnixTimeSeconds(),f=t-86_400;
        var all=new List<NetworkHostRow>();
        foreach(var id in row.Ids??[row.Id])if(await ProtectReader.RequestAsync("hosts",new{start=f,end=t,app=id,limit=1000},CancellationToken.None) is {} answer)all.AddRange(NetworkHostRow.Parse(answer));
        // One row per host; its port when it used one (GlassWire lists host:port).
        var hosts=all.GroupBy(h=>h.Address).Select(g=>new NetworkHostRow{Host=g.First().Host,Address=g.Key,Country=g.First().Country,Scope=g.First().Scope,
            Ports=string.Join(", ",g.SelectMany(x=>x.Ports.Split(", ",StringSplitOptions.RemoveEmptyEntries)).Distinct()),In=g.Sum(x=>x.In),Out=g.Sum(x=>x.Out)}).OrderByDescending(h=>h.In+h.Out).ToArray();
        protectHostCache[row.Id]=(now,hosts);
        return hosts;
    }

    internal void ShowProtectHosts(ProtectRow row,FrameworkElement at)=>ShowAppHosts(row,at);

    // Back to files with the program selected in its folder.
    internal void RevealProtectApp(ProtectRow row)
    {
        if(row.Path is not {Length:>0} path||Window.GetWindow(this) is not MainWindow main)return;
        Select(-1);main.RevealItem(path);
    }

    // The Traffic Monitor tab, filtered to the app.
    internal void ShowProtectInTraffic(ProtectRow row)
    {
        networkApp=row.Id;networkAppName=row.Name;networkAppKind=row.Kind;networkZoom=null;
        bool running=!networkLoad.IsCompleted;OpenNetworkTab(0);if(running)LoadNetwork();
    }

    internal void ProtectExpandForVerification(ProtectRow row)=>protectList.SelectedItem=row;
    internal ProtectRowDetails ProtectDetailsForVerification=>protectList.SelectedItem is {} item&&protectList.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem c&&c.Template?.FindName("Details",c) is ProtectRowDetails d?d:null;
    internal long? ProtectExpandedForVerification=>(protectList.SelectedItem as ProtectRow)?.Id;
    internal void ProtectRefreshForVerification()=>ShowProtect();
}

internal sealed class ProtectRowDetails:Border
{
    // The panel that owns the list (a template factory cannot take it as a value, and the Network view is shown
    // outside the panel's own tree): the row's list carries it in its Tag.
    PerformancePanel Panel=>TemplatedParent is ListViewItem item&&ItemsControl.ItemsControlFromItemContainer(item)?.Tag is PerformancePanel p?p:null;
    ProtectRow shown;
    readonly StackPanel hostRows=new();
    internal Task HostsLoad{get;private set;}=Task.CompletedTask;

    public ProtectRowDetails()
    {
        Margin=new Thickness(26,2,8,8);Padding=new Thickness(14,10,14,12);CornerRadius=new CornerRadius(6);BorderThickness=new Thickness(1);
        SetResourceReference(BackgroundProperty,"CardBackground");SetResourceReference(BorderBrushProperty,"CardBorder");SetResourceReference(TextElement.ForegroundProperty,"Palette.E8EEF6");
        AutomationProperties.SetName(this,"App details");
        // The row is as wide as all of Protect's columns, wider than the window: the details take the visible width,
        // so the hosts column and the firewall's reasons are not cut off on the right.
        HorizontalAlignment=HorizontalAlignment.Left;
        SetBinding(WidthProperty,new System.Windows.Data.Binding(nameof(ScrollViewer.ViewportWidth)){RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor,typeof(ScrollViewer),1),Converter=new VisibleWidth()});
        DataContextChanged+=(_,_)=>Fill();IsVisibleChanged+=(_,_)=>Fill();
    }

    static TextBlock Heading(string text)
    {
        var t=new TextBlock{Text=text,FontSize=11,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,6)};t.SetResourceReference(TextBlock.ForegroundProperty,"Muted");return t;
    }

    static FrameworkElement Line(string label,string value)
    {
        var row=new DockPanel{Margin=new Thickness(0,0,0,3)};
        var l=new TextBlock{Text=label,Width=76,FontSize=12};l.SetResourceReference(TextBlock.ForegroundProperty,"Muted");row.Children.Add(l);
        row.Children.Add(new TextBlock{Text=value,FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=value});
        return row;
    }

    Button ActionButton(string text,Action click)
    {
        var b=new Button{Content=text,Margin=new Thickness(0,0,6,0),Padding=new Thickness(10,3,10,3),MinHeight=28};b.SetResourceReference(StyleProperty,"AuxiliaryAction");
        b.Click+=(_,_)=>click();return b;
    }

    void Fill()
    {
        if(!IsVisible||DataContext is not ProtectRow row||ReferenceEquals(row,shown))return;
        shown=row;
        var grid=new Grid();
        foreach(var w in new[]{1.0,1.1,1.3})grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(w,GridUnitType.Star)});
        StackPanel Column(int i,string title)
        {
            var s=new StackPanel{Margin=new Thickness(i==0?0:18,0,0,0)};s.Children.Add(Heading(title));Grid.SetColumn(s,i);grid.Children.Add(s);return s;
        }
        // The program.
        var program=Column(0,"PROGRAM");
        var path=new TextBox{Text=row.Path??"No path recorded",IsReadOnly=true,BorderThickness=new Thickness(0),Background=Brushes.Transparent,Padding=new Thickness(0),TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(0,0,0,6)};
        path.SetResourceReference(TextBox.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(path,"Program path");program.Children.Add(path);
        program.Children.Add(Line("Publisher",row.Publisher is {Length:>0} p?p:"Unknown"));
        if(row.Version is {Length:>0} v)program.Children.Add(Line("Version",v));
        if(row.FirstSeen is {} first)program.Children.Add(Line("First seen",first.ToLocalTime().ToString("g")));
        if(row.LastSeen is {} last)program.Children.Add(Line("Last seen",last.ToLocalTime().ToString("g")));
        var actions=new WrapPanel{Margin=new Thickness(0,8,0,0)};
        var reveal=ActionButton("Open file location",()=>Panel?.RevealProtectApp(row));reveal.IsEnabled=row.Path is {Length:>0};actions.Children.Add(reveal);
        actions.Children.Add(ActionButton("Show in Traffic Monitor",()=>Panel?.ShowProtectInTraffic(row)));
        program.Children.Add(actions);
        if(row.Path is {Length:>0} file)_=ShowVirusTotal(row,file,program,actions);
        // The firewall, each direction in words.
        var firewall=Column(1,"FIREWALL");
        foreach(var (label,state,tip) in new[]{("Incoming",row.InText,row.InTip),("Outgoing",row.OutText,row.OutTip)})
        {
            var head=new TextBlock{FontSize=12,Margin=new Thickness(0,0,0,2)};
            head.Inlines.Add(new Run(label+": "));
            var s=new Run(state){FontWeight=FontWeights.SemiBold};s.SetResourceReference(TextElement.ForegroundProperty,state.StartsWith("Blocked")?"RiskHigh":"Palette.E8EEF6");head.Inlines.Add(s);
            firewall.Children.Add(head);
            var why=new TextBlock{Text=tip,FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)};why.SetResourceReference(TextBlock.ForegroundProperty,"Muted");firewall.Children.Add(why);
        }
        // The hosts.
        var hosts=Column(2,"HOSTS, LAST 24 HOURS");
        hostRows.Children.Clear();
        var wait=new TextBlock{Text="Loading…",FontSize=12};wait.SetResourceReference(TextBlock.ForegroundProperty,"Muted");hostRows.Children.Add(wait);
        hosts.Children.Add(hostRows);
        Child=grid;
        HostsLoad=LoadHosts(row);
    }

    // NET-99: the last VirusTotal answer kept for the file; nothing is asked here.
    async Task ShowVirusTotal(ProtectRow row,string file,StackPanel program,UIElement before)
    {
        var runner=VirusTotalRunner.Shared;var known=await Task.Run(()=>runner.Known(file));
        if(known!=null&&ReferenceEquals(row,shown))program.Children.Insert(program.Children.IndexOf(before),Line("VirusTotal",known.Summary));
    }

    async Task LoadHosts(ProtectRow row)
    {
        NetworkHostRow[] list;
        try{list=Panel==null?[]:await Panel.ProtectHostsAsync(row);}
        catch(InvalidOperationException error){if(ReferenceEquals(row,shown)){hostRows.Children.Clear();hostRows.Children.Add(new TextBlock{Text=error.Message,FontSize=12,TextWrapping=TextWrapping.Wrap});}return;}
        if(!ReferenceEquals(row,shown))return;
        hostRows.Children.Clear();
        if(list.Length==0){var none=new TextBlock{Text="No hosts in the last 24 hours",FontSize=12};none.SetResourceReference(TextBlock.ForegroundProperty,"Muted");hostRows.Children.Add(none);return;}
        foreach(var h in list.Take(6))
        {
            var line=new Grid{Margin=new Thickness(0,0,0,3)};
            line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(22)});line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(72)});line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(72)});
            if(h.Country!=null&&NetworkGeo.Flag(h.Country) is {} flag)line.Children.Add(new Image{Source=flag,Width=16,Height=11,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left});
            var name=new TextBlock{Text=h.Host,FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=(h.Host==h.Address?h.Address:$"{h.Host}\n{h.Address}")+(h.Ports.Length==0?"":$"\nPorts {h.Ports}")};Grid.SetColumn(name,1);line.Children.Add(name);
            var down=new TextBlock{Text="↓ "+MainWindow.Fmt(h.In),FontSize=12,TextAlignment=TextAlignment.Right};down.SetResourceReference(TextBlock.ForegroundProperty,"Accent");Grid.SetColumn(down,2);line.Children.Add(down);
            var up=new TextBlock{Text="↑ "+MainWindow.Fmt(h.Out),FontSize=12,TextAlignment=TextAlignment.Right};up.SetResourceReference(TextBlock.ForegroundProperty,"TransferWarn");Grid.SetColumn(up,3);line.Children.Add(up);
            AutomationProperties.SetName(line,$"{h.Host}: download {MainWindow.Fmt(h.In)}, upload {MainWindow.Fmt(h.Out)}");
            hostRows.Children.Add(line);
        }
        var all=ActionButton(list.Length==1?"Show the host":$"All {list.Length:N0} hosts",()=>{});
        all.HorizontalAlignment=HorizontalAlignment.Left;all.Margin=new Thickness(0,6,0,0);all.Click+=(_,_)=>Panel?.ShowProtectHosts(row,all);hostRows.Children.Add(all);
    }

    internal string TextForVerification
    {
        get
        {
            var parts=new List<string>();
            void Walk(DependencyObject d)
            {
                switch(d){case TextBlock t:parts.Add(new TextRange(t.ContentStart,t.ContentEnd).Text);break;case TextBox b:parts.Add(b.Text);break;case Button{Content:string s}:parts.Add(s);break;}
                foreach(var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())Walk(c);
            }
            Walk(this);return string.Join(" | ",parts);
        }
    }
    internal bool PanelFoundForVerification=>Panel!=null;
    // The details' right edge against the list's visible area.
    internal (double Right,double Viewport) FitForVerification=>FindAncestor<ScrollViewer>(this) is {} v?(TranslatePoint(new Point(ActualWidth,0),v).X,v.ViewportWidth):(double.NaN,double.NaN);
    static T FindAncestor<T>(DependencyObject d) where T:DependencyObject{for(d=VisualTreeHelper.GetParent(d);d!=null&&d is not T;d=VisualTreeHelper.GetParent(d)){}return d as T;}

    sealed class VisibleWidth:System.Windows.Data.IValueConverter
    {
        // The details' margins (26 + 8) and the group's indent.
        public object Convert(object value,Type t,object p,System.Globalization.CultureInfo c)=>value is double w&&w>0?Math.Max(240,w-50):DependencyProperty.UnsetValue;
        public object ConvertBack(object value,Type t,object p,System.Globalization.CultureInfo c)=>throw new NotSupportedException();
    }
    internal int HostRowsForVerification=>hostRows.Children.OfType<Grid>().Count();
}
