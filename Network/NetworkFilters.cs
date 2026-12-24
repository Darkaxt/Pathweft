using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// NET-94: what the Traffic Monitor narrows to beside the app filter. Publishers and "unsigned" add up (they both name
// programs); programs, countries and kinds of traffic narrow each other. The service adds up what is left; the
// direction only leaves one of its two sums out.
internal sealed class NetworkFilterSet
{
    internal readonly SortedSet<string> Publishers = new(StringComparer.CurrentCultureIgnoreCase), Countries = new(StringComparer.OrdinalIgnoreCase), Types = new(StringComparer.Ordinal);
    internal bool Unsigned;
    // Both (0), download (1) or upload (2).
    internal int Direction;
    internal bool ByProgram => Publishers.Count > 0 || Unsigned;
    internal bool Narrows => ByProgram || Countries.Count > 0 || Types.Count > 0;
    internal bool Any => Narrows || Direction != 0;
    internal string Key => string.Join("|", Publishers) + "#" + string.Join("|", Countries) + "#" + string.Join("|", Types) + "#" + Unsigned + Direction;
    internal void Clear() { Publishers.Clear(); Countries.Clear(); Types.Clear(); Unsigned = false; Direction = 0; }

    internal bool Takes(NetworkIdentity app) => app.Kind == "app" && (IsUnsigned(app) ? Unsigned : app.Publisher != null && Publishers.Contains(app.Publisher));
    internal static bool IsUnsigned(NetworkIdentity app) => app.Kind == "app" && !app.Signed && app.Path != null;
}

internal sealed partial class PerformancePanel
{
    readonly NetworkFilterSet networkFilters = new();
    readonly Button networkMoreFilters = new();
    readonly WrapPanel networkFilterChips = new() { Visibility = Visibility.Collapsed };
    readonly Popup networkFilterPopup = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom, PopupAnimation = PopupAnimation.Fade };
    readonly TextBox networkFilterSearch = new() { Margin = new(0, 0, 0, 8) };
    readonly StackPanel networkFilterRows = new();
    readonly Button[] networkDirections = [new(), new(), new()];
    // The countries of the whole range and their addresses, kept for a minute.
    (string Key, DateTimeOffset At, Dictionary<string, string[]> Addresses) networkCountryAddresses;
    string networkFilterIssue;

    // The toolbar's button and the row of chips under it.
    FrameworkElement BuildNetworkFilters(DockPanel bar)
    {
        NetworkToggle(networkMoreFilters, "More filters", "Filter by publisher, country, kind of traffic, unsigned programs or direction", "\uE9E9");
        networkMoreFilters.Click += (_, _) => OpenNetworkFilters();
        DockPanel.SetDock(networkMoreFilters, Dock.Left); bar.Children.Add(networkMoreFilters);
        var card = new Border { CornerRadius = new(8), BorderThickness = new(1), Padding = new(12, 12, 6, 10), Width = 380, Margin = new(0, 0, 8, 8) };
        card.SetResourceReference(Border.BackgroundProperty, "Palette.1C2029"); card.SetResourceReference(Border.BorderBrushProperty, "Palette.2EFFFFFF");
        card.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Palette.E8EEF6");
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.45 };
        var stack = new StackPanel(); card.Child = stack;
        networkFilterSearch.SetResourceReference(StyleProperty, "PerformanceFilter"); networkFilterSearch.Tag = "Search programs, publishers, countries, traffic";
        networkFilterSearch.Margin = new(0, 0, 6, 8);
        AutomationProperties.SetName(networkFilterSearch, "Search filters"); networkFilterSearch.TextChanged += (_, _) => ShowNetworkFilterRows();
        stack.Children.Add(networkFilterSearch);
        foreach (var (label, index) in new[] { ("Both", 0), ("Download only", 1), ("Upload only", 2) })
        {
            networkDirections[index].Content = label; AutomationProperties.SetName(networkDirections[index], label);
            networkDirections[index].Click += (_, _) => { networkFilters.Direction = index; NetworkFiltersChanged(); };
        }
        var directions = NetworkPill(networkDirections); directions.HorizontalAlignment = HorizontalAlignment.Left; directions.Margin = new(0, 0, 0, 8); stack.Children.Add(directions);
        stack.Children.Add(new ScrollViewer { Content = networkFilterRows, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        card.KeyDown += (_, e) => { if (e.Key == Key.Escape) { networkFilterPopup.IsOpen = false; e.Handled = true; } };
        networkFilterPopup.Child = card; networkFilterPopup.PlacementTarget = networkMoreFilters;
        var head = new StackPanel(); head.Children.Add(bar); head.Children.Add(networkFilterChips);
        head.SizeChanged += (_, e) => { if (e.WidthChanged && networkMoreFilters.Content is StackPanel { Children.Count: 2 } row) row.Children[1].Visibility = e.NewSize.Width < 620 ? Visibility.Collapsed : Visibility.Visible; };
        return head;
    }

    void OpenNetworkFilters()
    {
        networkFilterSearch.Text = ""; networkFilterIssue = null; ShowNetworkFilterRows();
        networkFilterPopup.IsOpen = true; networkFilterSearch.Focus();
        networkFilterLoad = ReadNetworkCountriesForPopupAsync();
    }
    Task networkFilterLoad = Task.CompletedTask;
    async Task ReadNetworkCountriesForPopupAsync()
    {
        var (start, end) = NetworkWindow();
        try { await NetworkIdentitiesAsync(CancellationToken.None); await NetworkCountryAddressesAsync(start, end, CancellationToken.None); }
        catch (InvalidOperationException error) { networkFilterIssue = error.Message; }
        if (!disposed) ShowNetworkFilterRows();
    }

    void NetworkFiltersChanged()
    {
        networkHoverCache.Clear(); ShowNetworkFilterChips(); ShowNetworkFilterRows(); LoadNetwork();
    }

    void ShowNetworkFilterChips()
    {
        networkFilterChips.Children.Clear();
        void Chip(string text, Action remove)
        {
            var chip = PerformanceDetailBar.Chip(text + "  \u2715", "Accent"); chip.Cursor = Cursors.Hand; chip.ToolTip = "Remove this filter";
            AutomationProperties.SetName(chip, "Remove filter " + text);
            chip.MouseLeftButtonUp += (_, _) => { remove(); NetworkFiltersChanged(); };
            networkFilterChips.Children.Add(chip);
        }
        foreach (var name in networkFilters.Publishers.ToArray()) Chip(name, () => networkFilters.Publishers.Remove(name));
        if (networkFilters.Unsigned) Chip("Unsigned programs", () => networkFilters.Unsigned = false);
        foreach (var code in networkFilters.Countries.ToArray()) Chip(NetworkGeo.Name(code), () => networkFilters.Countries.Remove(code));
        foreach (var type in networkFilters.Types.ToArray()) Chip(type, () => networkFilters.Types.Remove(type));
        if (networkFilters.Direction != 0) Chip(networkFilters.Direction == 1 ? "Download only" : "Upload only", () => networkFilters.Direction = 0);
        if (networkFilterChips.Children.Count > 1)
        {
            var clear = PerformanceDetailBar.Chip("Clear all", "Muted"); clear.Cursor = Cursors.Hand; AutomationProperties.SetName(clear, "Clear all filters");
            clear.MouseLeftButtonUp += (_, _) => { networkFilters.Clear(); NetworkFiltersChanged(); };
            networkFilterChips.Children.Add(clear);
        }
        networkFilterChips.Margin = new(0, 0, 0, 2);
        networkFilterChips.Visibility = networkFilters.Any ? Visibility.Visible : Visibility.Collapsed;
        networkMoreFilters.Tag = networkFilters.Any ? "on" : null;
    }

    // The popup's list: what is chosen first, then what the range has most of; without a search each group shows its first rows.
    void ShowNetworkFilterRows()
    {
        for (int i = 0; i < 3; i++) networkDirections[i].Tag = networkFilters.Direction == i ? "on" : null;
        networkFilterRows.Children.Clear();
        string search = networkFilterSearch.Text.Trim(); int shown = 0;
        bool Fits(string name) => search.Length == 0 || name.Contains(search, StringComparison.CurrentCultureIgnoreCase);
        void Group(string title, IEnumerable<(string Name, bool On, ImageSource Icon, Action Toggle)> items, int first)
        {
            var all = items.Where(x => Fits(x.Name)).OrderByDescending(x => x.On).ToArray(); if (all.Length == 0) return;
            shown += all.Length;
            var head = new TextBlock { Text = title, FontSize = 11, Margin = new(8, networkFilterRows.Children.Count == 0 ? 0 : 10, 0, 3) }; head.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); networkFilterRows.Children.Add(head);
            int take = search.Length > 0 ? 40 : Math.Max(first, all.Count(x => x.On));
            foreach (var item in all.Take(take)) networkFilterRows.Children.Add(FilterRow(item.Name, item.On, item.Icon, item.Toggle));
            if (all.Length > take)
            {
                var more = new TextBlock { Text = $"{all.Length - take:N0} more: type to find them", FontSize = 11, Margin = new(8, 2, 0, 0) }; more.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); networkFilterRows.Children.Add(more);
            }
        }
        static Action Switch(SortedSet<string> set, string name) => () => { if (!set.Remove(name)) set.Add(name); };
        if (search.Length > 0)
            Group("Programs", networkAppRows.Where(r => r.Kind != "tunnel").OrderByDescending(r => r.In + r.Out).Select(r => (r.Name ?? "?", networkApp == r.App, r.Icon, (Action)(() =>
            {
                bool on = networkApp != r.App; networkApp = on ? r.App : null; networkAppName = on ? r.Name : null; networkAppKind = on ? r.Kind : null;
            }))), 8);
        var traffic = networkAppRows.GroupBy(r => r.App).ToDictionary(g => g.Key, g => g.Sum(r => r.In + r.Out));
        var apps = networkIdentities.Where(i => i.Kind == "app").ToArray();
        if (networkFilters.Unsigned || apps.Any(NetworkFilterSet.IsUnsigned))
            Group("Signature", [("Unsigned programs", networkFilters.Unsigned, null, () => networkFilters.Unsigned = !networkFilters.Unsigned)], 1);
        Group("Publishers", apps.Where(i => !string.IsNullOrEmpty(i.Publisher)).GroupBy(i => i.Publisher, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => (g.Key, Sum: g.Sum(i => traffic.GetValueOrDefault(i.Id)))).OrderByDescending(g => g.Sum).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => (g.Key, networkFilters.Publishers.Contains(g.Key), (ImageSource)null, Switch(networkFilters.Publishers, g.Key))), 6);
        var sizes = networkPortRows.ToDictionary(p => p.Name, p => p.In + p.Out);
        Group("Kind of traffic", NetworkTrafficTypes.Ports.Keys.OrderByDescending(n => sizes.GetValueOrDefault(n)).Select(n => (n, networkFilters.Types.Contains(n), (ImageSource)null, Switch(networkFilters.Types, n))), 5);
        var known = networkCountryAddresses.Addresses;
        Group("Countries", (known?.Keys ?? Enumerable.Empty<string>()).Union(networkFilters.Countries, StringComparer.OrdinalIgnoreCase).OrderByDescending(c => known != null && known.TryGetValue(c, out var a) ? a.Length : 0)
            .Select(c => (NetworkGeo.Name(c), networkFilters.Countries.Contains(c), NetworkGeo.Flag(c), Switch(networkFilters.Countries, c))), 8);
        string note = networkFilterIssue ?? (known == null ? "Reading the countries of this range…" : shown == 0 ? "Nothing in this range has this name" : null);
        if (note != null)
        {
            var text = new TextBlock { Text = note, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new(8, 8, 8, 0) }; text.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); networkFilterRows.Children.Add(text);
        }
    }

    Button FilterRow(string name, bool on, ImageSource icon, Action toggle)
    {
        var line = new DockPanel();
        var mark = new TextBlock { Text = on ? "\uE73E" : "", FontFamily = new("Segoe Fluent Icons"), FontSize = 12, Width = 20, VerticalAlignment = VerticalAlignment.Center }; mark.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        line.Children.Add(mark);
        if (icon != null) line.Children.Add(new Image { Source = icon, Width = 16, Height = 14, Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        line.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = name });
        var button = new Button { Content = line, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 28, Margin = new(0, 0, 6, 0) };
        button.SetResourceReference(StyleProperty, "Ghost"); button.SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6");
        AutomationProperties.SetName(button, name); AutomationProperties.SetItemStatus(button, on ? "On" : "Off");
        button.Click += (_, _) => { toggle(); NetworkFiltersChanged(); };
        return button;
    }

    // The service's filter for these choices, or null. An empty list matches nothing.
    async Task<object> NetworkFilterAsync(DateTimeOffset start, DateTimeOffset end, NetworkIdentity[] identities, CancellationToken token)
    {
        if (!networkFilters.Narrows) return null;
        long[] apps = networkFilters.ByProgram ? identities.Where(networkFilters.Takes).Select(i => i.Id).ToArray() : null;
        string[] ports = networkFilters.Types.Count > 0 ? networkFilters.Types.SelectMany(t => NetworkTrafficTypes.Ports.GetValueOrDefault(t) ?? []).ToArray() : null;
        string[] ips = null;
        if (networkFilters.Countries.Count > 0)
        {
            var addresses = await NetworkCountryAddressesAsync(start, end, token);
            ips = networkFilters.Countries.SelectMany(c => addresses.GetValueOrDefault(c) ?? []).ToArray();
        }
        return new { apps, ips, ports };
    }

    // Every country of the whole range, not of the zoomed part, so the filter means the same while the graph is zoomed.
    async Task<Dictionary<string, string[]>> NetworkCountryAddressesAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken token)
    {
        string key = networkRange.SelectedItem as string; var kept = networkCountryAddresses;
        if (kept.Addresses != null && kept.Key == key && DateTimeOffset.UtcNow - kept.At < TimeSpan.FromMinutes(1)) return kept.Addresses;
        var answer = await networkClient.RequestAsync("hosts", new { start = start.ToUnixTimeSeconds(), end = end.ToUnixTimeSeconds(), limit = 10_000 }, token)
            ?? throw new InvalidOperationException(networkClient.LastError ?? "The network monitor service is not running.");
        var found = await Task.Run(() => NetworkHostRow.Parse(answer).Where(h => h.Country != null).GroupBy(h => h.Country, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(h => h.Address).ToArray(), StringComparer.OrdinalIgnoreCase), token);
        networkCountryAddresses = (key, DateTimeOffset.UtcNow, found);
        return found;
    }

    // A service from before the filters ignores them; its sums would be shown as if they were filtered.
    static void NeedsNetworkFilters(object filter, System.Text.Json.JsonElement usage)
    {
        if (filter != null && !usage.TryGetProperty("left_out", out _)) throw new InvalidOperationException("The network monitor service is older than Pathweft and cannot filter yet. Restart it, or install Pathweft again.");
    }

    // A refused filter (an old range) leaves no unfiltered numbers behind.
    void ClearRefusedFilter()
    {
        if (!networkFilters.Narrows) return;
        networkAppRows = []; ShowNetworkApps([]); networkHostRows = []; networkPortRows = []; networkMapHosts = []; networkLookupRows = []; networkTotals = new(0, 0); networkScopes.Clear(); networkSplit = "";
        foreach (var chart in new[] { networkChart, networkNavigator }) { chart.Set([], "minute"); chart.SetPins([]); }
        ShowNetworkSummary(); if (networkColumnsShown) ShowNetworkColumnsData(); if (networkMapShown) ShowNetworkMap(); if (networkLookupsShown) ShowNetworkLookups();
        networkLegend.Children.Clear();
    }

    NetworkTraffic Directed(NetworkTraffic x) => networkFilters.Direction switch { 1 => x with { Out = 0 }, 2 => x with { In = 0 }, _ => x };
    NetworkChart.Bucket[] Directed(NetworkChart.Bucket[] buckets) => networkFilters.Direction == 0 ? buckets
        : buckets.Select(b => networkFilters.Direction == 1 ? b with { Out = b.Out == null ? null : 0 } : b with { In = b.In == null ? null : 0 }).ToArray();
    NetworkHostRow[] OnlyHosts(NetworkHostRow[] hosts) => networkFilters.Direction == 0 ? hosts : hosts.Select(h => h.Only(networkFilters.Direction)).Where(h => h.In + h.Out > 0).ToArray();
    // The rates now are of whole programs, so with a narrower filter they are not known.
    string NetworkRateText(double rate, bool down) => networkFilters.Narrows ? "" : Rate(networkFilters.Direction == (down ? 2 : 1) ? 0 : rate);

#if DEBUG
    internal NetworkFilterSet NetworkFiltersForVerification => networkFilters;
    internal Task NetworkFilterLoadForVerification => networkFilterLoad;
    internal void NetworkFiltersChangedForVerification() => NetworkFiltersChanged();
    internal string[] NetworkFilterChipsForVerification => networkFilterChips.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text).ToArray();
    internal string[] NetworkFilterRowsForVerification => networkFilterRows.Children.OfType<Button>().Select(AutomationProperties.GetName).ToArray();
    internal string[] NetworkFilterGroupsForVerification => networkFilterRows.Children.OfType<TextBlock>().Select(t => t.Text).ToArray();
    internal Popup NetworkFilterPopupForVerification => networkFilterPopup;
    internal void OpenNetworkFiltersForVerification(string search) { OpenNetworkFilters(); networkFilterSearch.Text = search ?? ""; }
#endif
}
