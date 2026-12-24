using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace FileExplorer;

// NET-77: one app's DNS lookups of one name and record type over the range, failed ones included.
public sealed class NetworkLookupRow
{
    public long App{get;init;}
    public string AppName{get;init;}
    public string Name{get;init;}
    public string Type{get;init;}
    public long Count{get;init;}
    public long Failed{get;init;}
    public long First{get;init;}
    public long Last{get;init;}
    public string Outcome{get;init;}
    public string Domain=>string.IsNullOrEmpty(Type)?Name:$"{Name}  {Type}";
    public string CountText=>Count.ToString("N0",CultureInfo.CurrentCulture);
    public string FailedText=>Failed==0?"":Failed.ToString("N0",CultureInfo.CurrentCulture);
    public string FirstText=>Stamp(First);
    public string LastText=>Stamp(Last);
    public string OutcomeText=>PerformancePanel.LookupOutcome(Outcome);
    public string OutcomeTip=>PerformancePanel.LookupOutcomeTip(Outcome);
    static string Stamp(long seconds)=>seconds<=0?"":DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime().ToString("g",CultureInfo.CurrentCulture);

    internal static NetworkLookupRow[] Parse(JsonElement answer)
    {
        if(!answer.TryGetProperty("lookups",out var list)||list.ValueKind!=JsonValueKind.Array)return [];
        return list.EnumerateArray().Select(e=>new NetworkLookupRow
        {
            App=NetworkTraffic.Long(e,"app"),Name=Text(e,"name"),Type=Text(e,"type"),Count=NetworkTraffic.Long(e,"count"),Failed=NetworkTraffic.Long(e,"failed"),
            First=NetworkTraffic.Long(e,"first"),Last=NetworkTraffic.Long(e,"last"),Outcome=Text(e,"outcome"),
        }).Where(r=>r.Name.Length>0).ToArray();
    }

    internal static string Text(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
}

// NET-77, CTRLD-12: one minute's lookups of one name by one app, to match a Control D decision to the app that asked.
internal sealed record NetworkLookupSpan(long App,string Name,string Type,string Outcome,long First,long Last,long Count)
{
    internal static NetworkLookupSpan[] Parse(JsonElement answer)
    {
        if(!answer.TryGetProperty("spans",out var list)||list.ValueKind!=JsonValueKind.Array)return [];
        return list.EnumerateArray().Select(e=>new NetworkLookupSpan(NetworkTraffic.Long(e,"app"),NetworkLookupRow.Text(e,"name").TrimEnd('.').ToLowerInvariant(),
            NetworkLookupRow.Text(e,"type"),NetworkLookupRow.Text(e,"outcome"),NetworkTraffic.Long(e,"first"),NetworkTraffic.Long(e,"last"),NetworkTraffic.Long(e,"count")))
            .Where(s=>s.Name.Length>0).ToArray();
    }
}

internal sealed partial class PerformancePanel
{
    // NET-77: the Lookups mode of the Traffic Monitor: every name an app looked up, failed lookups included.
    readonly ListView networkLookupsList=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent};
    readonly Button networkLookupsMode=new();
    bool networkLookupsShown;
    NetworkLookupRow[] networkLookupRows=[];
    // CTRLD-12: the seconds around a lookup within which a Control D decision of the same name counts as its answer.
    internal const int LookupMatchSeconds=5;

    internal static string LookupOutcome(string outcome)=>outcome switch
    {
        "answered"=>"Answered",
        "zero"=>"0.0.0.0 answer",
        "empty"=>"No address",
        "nxdomain"=>"No such name",
        "refused"=>"Refused",
        "timeout"=>"Timed out",
        "failed"=>"Failed",
        null or ""=>"",
        _=>outcome,
    };

    internal static string LookupOutcomeTip(string outcome)=>outcome switch
    {
        "answered"=>"The resolver answered with an address",
        "zero"=>"The resolver answered 0.0.0.0 or ::, the usual answer of a DNS filter that blocks the name",
        "empty"=>"The lookup succeeded without an address, for example a name with only other records",
        "nxdomain"=>"The resolver said the name does not exist",
        "refused"=>"The resolver refused to answer",
        "timeout"=>"The resolver did not answer in time",
        "failed"=>"The lookup failed",
        _=>"",
    };

    void BuildNetworkLookups(Grid main)
    {
        networkLookupsList.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(networkLookupsList,"DNS lookups per app");
        VirtualizingPanel.SetIsVirtualizing(networkLookupsList,true);VirtualizingPanel.SetVirtualizationMode(networkLookupsList,VirtualizationMode.Recycling);ScrollViewer.SetCanContentScroll(networkLookupsList,true);
        var item=new Style(typeof(ListViewItem)){BasedOn=Application.Current?.TryFindResource(typeof(ListViewItem)) as Style};
        item.Setters.Add(new Setter(AutomationProperties.NameProperty,new MultiBinding{StringFormat="{0}, {1}, {2} lookups, {3}",Bindings={new Binding("AppName"),new Binding("Domain"),new Binding("CountText"),new Binding("OutcomeText")}}));
        networkLookupsList.ItemContainerStyle=item;
        var view=new GridView{AllowsColumnReorder=false};
        view.Columns.Add(new GridViewColumn{Header="App",CellTemplate=TextCell("AppName"),Width=200});
        view.Columns.Add(new GridViewColumn{Header="Domain",CellTemplate=TextCell("Domain"),Width=300});
        view.Columns.Add(new GridViewColumn{Header="Lookups",DisplayMemberBinding=new Binding("CountText"),Width=80});
        view.Columns.Add(new GridViewColumn{Header="Failed",DisplayMemberBinding=new Binding("FailedText"),Width=70});
        view.Columns.Add(new GridViewColumn{Header="First seen",DisplayMemberBinding=new Binding("FirstText"),Width=140});
        view.Columns.Add(new GridViewColumn{Header="Last seen",DisplayMemberBinding=new Binding("LastText"),Width=140});
        view.Columns.Add(new GridViewColumn{Header="Latest outcome",CellTemplate=LookupOutcomeCell(),Width=140});
        networkLookupsList.View=view;networkLookupsList.Visibility=Visibility.Collapsed;
        Grid.SetRow(networkLookupsList,1);main.Children.Add(networkLookupsList);
    }

    static DataTemplate LookupOutcomeCell()
    {
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("OutcomeText"));text.SetBinding(FrameworkElement.ToolTipProperty,new Binding("OutcomeTip"));
        text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        return new DataTemplate{VisualTree=text};
    }

    // NET-77: the lookups over the shown range, named with the network monitor's app names.
    async Task LoadNetworkLookupsAsync(long f,long t,NetworkIdentity[] identities,CancellationToken token)
    {
        NetworkLookupRow[] rows;
        try
        {
            var answer=await ColumnsReader.RequestAsync("lookups",new{start=f,end=t,app=networkApp,limit=1000},token);
            if(token.IsCancellationRequested)return;
            var names=identities.GroupBy(i=>i.Id).ToDictionary(g=>g.Key,g=>g.First().Name);
            NetworkLookupRow[] parsed=answer is {} a?NetworkLookupRow.Parse(a):[];
            // An app seen only through its lookups since the identities were read is asked for by id.
            var missing=parsed.Select(r=>r.App).Distinct().Where(id=>!names.ContainsKey(id)).ToArray();
            if(missing.Length>0&&await ColumnsReader.RequestAsync("apps",new{ids=missing},token) is {} found&&found.TryGetProperty("apps",out var list)&&list.ValueKind==JsonValueKind.Array)
                foreach(var e in list.EnumerateArray())names[NetworkTraffic.Long(e,"id")]=NetworkLookupRow.Text(e,"name");
            if(token.IsCancellationRequested)return;
            // NET-94: publisher and "unsigned" name programs; a lookup has no country, port or direction.
            var chosen=networkFilters.ByProgram?identities.Where(networkFilters.Takes).Select(i=>i.Id).ToHashSet():null;
            rows=parsed.Where(r=>chosen==null||chosen.Contains(r.App)).Select(r=>new NetworkLookupRow{App=r.App,AppName=names.GetValueOrDefault(r.App) is {Length:>0} n?n:$"App {r.App}",
                Name=r.Name,Type=r.Type,Count=r.Count,Failed=r.Failed,First=r.First,Last=r.Last,Outcome=r.Outcome}).ToArray();
        }
        catch(InvalidOperationException){rows=[];}
        catch(OperationCanceledException){return;}
        if(token.IsCancellationRequested)return;
        networkLookupRows=rows;ShowNetworkLookups();
    }

    void ShowNetworkLookups()=>networkLookupsList.ItemsSource=networkLookupRows;

    internal NetworkLookupRow[] NetworkLookupRowsForVerification=>networkLookupRows;
    internal bool NetworkLookupsShownForVerification=>networkLookupsShown&&networkLookupsList.Visibility==Visibility.Visible;

    // CTRLD-12: which app looked up a decision's name. A lookup matches when the name is the same, the record type is
    // the same where both are known, and the decision fell within LookupMatchSeconds of the lookup's minute span.
    // One app is named; several stay unknown with their names; none returns null.
    internal static string LookupApp(string domain,IEnumerable<string> types,IEnumerable<long> atSeconds,NetworkLookupSpan[] spans,IReadOnlyDictionary<long,string> names)
    {
        var typeSet=types.Where(x=>!string.IsNullOrEmpty(x)).ToHashSet(StringComparer.OrdinalIgnoreCase);var times=atSeconds.ToArray();
        var apps=spans.Where(s=>string.Equals(s.Name,domain,StringComparison.OrdinalIgnoreCase)
                &&(typeSet.Count==0||string.IsNullOrEmpty(s.Type)||typeSet.Contains(s.Type))
                &&times.Any(at=>at>=s.First-LookupMatchSeconds&&at<=s.Last+LookupMatchSeconds))
            .Select(s=>s.App).Distinct().ToArray();
        string Name(long id)=>names.GetValueOrDefault(id) is {Length:>0} n?n:$"App {id}";
        return apps.Length switch
        {
            0=>null,
            1=>Name(apps[0])+" · looked up",
            _=>"Unknown: looked up by "+string.Join(", ",apps.Select(Name).Distinct().OrderBy(n=>n,StringComparer.CurrentCultureIgnoreCase)),
        };
    }
}
