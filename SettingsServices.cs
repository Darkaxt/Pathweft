using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using FileExplorer.Search;

namespace FileExplorer;

// SERVICES-01: Settings > Services, the index and network monitor services' state, metrics and settings in one place.
public partial class SettingsWindow
{
    // SERVICES-02: the network monitor's figures as chips, tiles, a size bar and a history table.
    internal sealed record ServiceChip(string Text, Brush Dot)
    {
        public Visibility DotVisible => Dot == null ? Visibility.Collapsed : Visibility.Visible;
    }
    internal sealed record ServiceTile(string Value, string Label, string Detail = null, Brush ValueBrush = null)
    {
        public Visibility DetailVisible => string.IsNullOrEmpty(Detail) ? Visibility.Collapsed : Visibility.Visible;
        public string Tip => string.IsNullOrEmpty(Detail) ? $"{Label}: {Value}" : $"{Label}: {Value} ({Detail})";
    }
    internal sealed record ServiceHistoryRow(string Level, string Since, string Kept);
    internal const string NetworkServiceName = "PathweftNetwork";
    internal NetworkClient ServicesNetwork = NetworkClient.Shared;
    int networkServiceRefresh;

    internal async Task RefreshServices()
    {
        await Task.WhenAll(RefreshIndex(), RefreshNetworkService(), RefreshHardwareService(), RefreshDownloadsService());
    }

    internal const string HardwareServiceName = "PathweftHardware";
    void HardwareServiceThermals_Click(object sender, RoutedEventArgs e) => SelectThermals();

    /// THERM-12: the hardware service's state, uptime, samples, PawnIO (CPU temperature) and its data on disk.
    internal async Task RefreshHardwareService()
    {
        string state = ServiceState(HardwareServiceName, out _);
        Thermals.HardwareHealth health = null; string failure = null;
        try { using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3)); health = await Thermals.HardwareClient.HealthAsync(cancel.Token); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or OperationCanceledException) { failure = ex.Message; }
        Brush accent = ServiceBrush("Accent"), high = ServiceBrush("RiskHigh"), caution = ServiceBrush("RiskCaution");
        if (health == null)
        {
            HardwareServiceStatus.Text = state switch
            {
                "Not installed" => "The taskbar readout, Thermals and the CPU and GPU temperatures need it; Pathweft's setup installs it.",
                "Running" => "The service runs but does not answer" + (failure is { Length: > 0 } why ? ": " + why : "."),
                _ => "No temperatures until it runs again.",
            };
            HardwareServiceStatus.Visibility = Visibility.Visible;
            HardwareServiceChips.ItemsSource = new[] { new ServiceChip(state == "Running" ? "Not answering" : state, state == "Not installed" ? caution : high) };
            HardwareServiceTiles.Visibility = Visibility.Collapsed;
            return;
        }
        HardwareServiceStatus.Visibility = Visibility.Collapsed;
        var chips = new List<ServiceChip> { new("Running", accent), new(health.PawnIo ? "CPU temperature" : "No CPU temperature (needs PawnIO)", health.PawnIo ? accent : caution) };
        if (ProcessMemory("pathweft-hardwared") is { } memory) chips.Add(new(memory, null));
        HardwareServiceChips.ItemsSource = chips;
        var tiles = new List<ServiceTile>();
        if (health.Uptime is { } up) tiles.Add(Tile(Uptime(up), "Uptime"));
        tiles.Add(Tile(health.Samples.ToString("N0", CultureInfo.CurrentCulture), "Samples", health.LastSample is { } last ? "last " + Ago(last) : null));
        if (health.Errors > 0) tiles.Add(Tile(health.Errors.ToString("N0", CultureInfo.CurrentCulture), "Read errors", null, high));
        tiles.Add(Tile(MainWindow.Fmt(health.DataBytes), "History on disk"));
        if (health.CpuName is { Length: > 0 } cpu) tiles.Add(Tile(cpu, "CPU"));
        if (health.GpuName is { Length: > 0 } gpu) tiles.Add(Tile(gpu, "GPU"));
        HardwareServiceTiles.ItemsSource = tiles;
        HardwareServiceTiles.Visibility = Visibility.Visible;
    }

    async void ServicesRefresh_Click(object sender, RoutedEventArgs e) => await RefreshServices();

    void OpenServices_Click(object sender, RoutedEventArgs e) => ShowServices();

    internal void ShowServices(ServicesSection? section = null)
    {
        foreach (System.Windows.Controls.ListBoxItem item in SettingsCategories.Items)
            if (ReferenceEquals(item.Tag, ServicesCard)) { SettingsCategories.SelectedItem = item; break; }
        if (section is { } shown) ShowServicesSection(shown);
    }

    // SERVICES-05: the page shows one service at a time, chosen in a segmented pill (the Network view's
    // NetworkPill and NetworkSegment) beside Refresh, instead of all four one under the other.
    internal enum ServicesSection { Index, Network, Hardware, ControlD, Downloads }
    readonly System.Windows.Controls.Button[] servicesTabs = new System.Windows.Controls.Button[5];
    internal ServicesSection ServicesShown { get; private set; }
    internal IReadOnlyList<System.Windows.Controls.Button> ServicesTabs => servicesTabs;

    void BuildServicesTabs()
    {
        (string Glyph, string Label, string Tip)[] tabs =
        [
            ("\ue721", "Index", "The Pathweft index and indexed contents"),
            ("\ue968", "Network", "The network monitor"),
            ("\ue9f5", "Hardware", "The hardware service"),
            ("\uea18", "Control D", "Control D"),
            ("\ue896", "Downloads", "The downloads service"),
        ];
        for (int i = 0; i < tabs.Length; i++)
        {
            var section = (ServicesSection)i;
            servicesTabs[i] = PerformancePanel.NetworkSegment(new System.Windows.Controls.Button(), tabs[i].Glyph, tabs[i].Label, tabs[i].Label);
            servicesTabs[i].ToolTip = tabs[i].Tip;
            servicesTabs[i].Click += (_, _) => ShowServicesSection(section);
        }
        var pill = PerformancePanel.NetworkPill(servicesTabs);
        pill.HorizontalAlignment = HorizontalAlignment.Left;
        // Five tabs: when the page is narrower than the pill (a scroll bar, a small window), the pill shrinks to fit
        // instead of cutting off the last tab.
        ServicesTabsHost.Content = new System.Windows.Controls.Viewbox { Child = pill, Stretch = System.Windows.Media.Stretch.Uniform, StretchDirection = System.Windows.Controls.StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left };
        ShowDownloadsSettings();
        ShowServicesSection(ServicesSection.Index);
    }

    internal void ShowServicesSection(ServicesSection section)
    {
        ServicesShown = section;
        UIElement[] panes = [ServicesIndexPane, ServicesNetworkPane, ServicesHardwarePane, ServicesControlDPane, ServicesDownloadsPane];
        for (int i = 0; i < panes.Length; i++)
        {
            panes[i].Visibility = i == (int)section ? Visibility.Visible : Visibility.Collapsed;
            servicesTabs[i].Tag = i == (int)section ? "on" : null;
        }
    }

    static string Uptime(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalDays >= 1 ? $"{(int)t.TotalDays} d {t.Hours} h" : t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{Math.Max(1, (int)t.TotalMinutes)} min";
    }

    static string Ago(DateTimeOffset when)
    {
        var age = DateTimeOffset.Now - when;
        if (age < TimeSpan.FromMinutes(1)) return "just now";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} min ago";
        if (age < TimeSpan.FromDays(1)) return $"{(int)age.TotalHours} h ago";
        return when.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
    }

    static DateTimeOffset? Time(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
        && DateTimeOffset.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
    static long? Long(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : null;
    static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static JsonElement Child(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;

    // The Windows service's state: running, stopped, starting… or not installed.
    internal static string ServiceState(string name, out bool running)
    {
        running = false;
        try
        {
            uint state = MaintenanceServices.Read(name).State;
            running = state == 4;
            return state switch { 1 => "Stopped", 2 => "Starting", 3 => "Stopping", 4 => "Running", 5 => "Resuming", 6 => "Pausing", 7 => "Paused", _ => "State " + state };
        }
        catch (Win32Exception ex) { return ex.NativeErrorCode == 1060 ? "Not installed" : "Unknown (" + ex.Message + ")"; }
    }

    // Memory of the service process, from the system's process list (no handle on the SYSTEM process needed).
    static string ProcessMemory(string processName)
    {
        try
        {
            var processes = Process.GetProcessesByName(processName);
            try { return processes.Length == 0 ? null : MainWindow.Fmt(processes.Sum(p => p.PrivateMemorySize64)) + " memory"; }
            finally { foreach (var p in processes) p.Dispose(); }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { return null; }
    }

    Brush ServiceBrush(string key) => TryFindResource(key) as Brush;
    Brush Plain => ServiceBrush("Palette.E8EEF6") ?? Brushes.White;
    ServiceTile Tile(string value, string label, string detail = null, Brush brush = null) => new(value, label, detail, brush ?? Plain);
    static string Millis(long micros) => micros >= 1000 ? $"{micros / 1000.0:N1} ms" : $"{micros:N0} µs";

    internal async Task RefreshNetworkService(string action = null)
    {
        int generation = ++networkServiceRefresh;
        NetworkServiceStatus.Text = "Reading the network monitor's status…";
        NetworkServiceStatus.Visibility = Visibility.Visible;
        string state = ServicesNetwork == NetworkClient.Shared ? ServiceState(NetworkServiceName, out _) : "Running";
        JsonElement? health = null, protect = null, moves = null; string failure = null, protectFailure = null;
        try { health = await ServicesNetwork.RequestAsync("health", null, CancellationToken.None); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException) { failure = ex.Message; }
        if (health != null)
        {
            try { protect = await ServicesNetwork.RequestAsync("protect_list", null, CancellationToken.None); moves = await ServicesNetwork.RequestAsync("protect_migrate_status", null, CancellationToken.None); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { protectFailure = ex.Message; }
        }
        if (generation != networkServiceRefresh) return;
        Brush accent = ServiceBrush("Accent"), high = ServiceBrush("RiskHigh"), caution = ServiceBrush("RiskCaution");
        if (health is not { } h)
        {
            NetworkServiceStatus.Text = state switch
            {
                "Not installed" => "The Network view, its widgets and Protect need it; Pathweft's setup installs it.",
                "Running" => "The service runs but does not answer" + ((failure ?? ServicesNetwork.LastError) is { Length: > 0 } why ? ": " + why : "."),
                _ => "The Network view shows no traffic until it runs again.",
            };
            NetworkServiceChips.ItemsSource = new[] { new ServiceChip(state == "Running" ? "Not answering" : state, state == "Not installed" ? caution : high) };
            NetworkServiceDetails.Visibility = Visibility.Collapsed;
            NetworkServiceActionStatus.Text = action ?? "";
            return;
        }
        NetworkServiceStatus.Visibility = Visibility.Collapsed;
        var memory = ServicesNetwork == NetworkClient.Shared ? ProcessMemory("pathweft-netd") : null;
        var runtime = Child(h, "runtime"); var session = Child(runtime, "session"); var writer = Child(runtime, "writer");
        bool capturing = Child(session, "running").ValueKind == JsonValueKind.True;
        var chips = new List<ServiceChip> { new("Running", accent), new(capturing ? "Recording" : "Not recording", capturing ? accent : high) };
        if (memory != null) chips.Add(new(memory, null));
        NetworkServiceChips.ItemsSource = chips;

        var losses = Child(session, "losses");
        long lost = (Long(losses, "events") ?? 0) + (Long(losses, "realtime_buffers") ?? 0) + (Long(losses, "log_buffers") ?? 0);
        NetworkCaptureTiles.ItemsSource = new[]
        {
            Tile($"{Long(session, "callbacks") ?? 0:N0}", "events recorded"),
            Tile($"{lost:N0}", "events lost", null, lost == 0 ? Plain : high),
            Tile(Long(session, "delivery_lag_max_ms") is long lag ? $"{lag:N0} ms" : "–", "longest delivery lag",
                Long(session, "callback_max_us") is long slowest ? "slowest event " + Millis(slowest) : null),
        };

        long errors = Long(writer, "errors") ?? 0;
        long pending = Long(runtime, "pending_rows") ?? 0;
        NetworkWritingHeading.Text = Time(writer, "last_write") is { } last ? "Writing · last write " + Ago(last) : "Writing · nothing written yet";
        NetworkWritingTiles.ItemsSource = new[]
        {
            Tile($"{Long(writer, "rows_written") ?? 0:N0}", "rows written since the service started"),
            Tile($"{pending:N0}", "rows waiting", null, pending > 10_000 ? caution : Plain),
            Tile($"{errors:N0}", "write errors", errors == 0 ? null : Text(writer, "last_error"), errors == 0 ? Plain : high),
        };

        var store = Child(h, "store"); var retention = Child(h, "retention");
        long used = Long(store, "used_bytes") ?? 0;
        long? cap = Long(retention, "size_cap_mb") is long mb ? mb * 1024 * 1024 : null;
        NetworkDatabaseUsed.Text = MainWindow.Fmt(used) + " used";
        NetworkDatabaseLimit.Text = cap is long c ? "of " + MainWindow.Fmt(c) + $" ({Math.Min(100, used * 100.0 / Math.Max(1, c)):N0}%)" : "no size limit";
        NetworkDatabaseBar.Value = cap is long limit ? Math.Min(1, used / (double)Math.Max(1, limit)) : 0;
        NetworkDatabaseBar.Foreground = cap is long l2 && used > l2 * 0.9 ? caution : accent;
        var dbTiles = new List<ServiceTile>();
        if (Long(store, "file_bytes") is long file) dbTiles.Add(Tile(MainWindow.Fmt(file), "on disk"));
        if (Long(store, "bytes_per_day_estimate") is long perDay) dbTiles.Add(Tile(MainWindow.Fmt(perDay), "added a day, about"));
        NetworkDatabaseTiles.ItemsSource = dbTiles;
        NetworkDatabaseTiles.Visibility = dbTiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var tiers = Child(store, "tiers");
        ServiceHistoryRow Tier(string tier, string label, string kept) => new(label, Text(Child(tiers, tier), "from") is string from ? Short(from) : "none yet", kept);
        NetworkHistoryRows.ItemsSource = new[]
        {
            Tier("fine", "Each connection", $"{Long(retention, "fine_days") ?? 14} days"),
            Tier("minute", "Per minute", $"{Long(retention, "minute_hours") ?? 48} hours"),
            Tier("hour", "Per hour", $"{Long(retention, "hour_days") ?? 90} days"),
            Tier("day", "Per day", $"{Long(retention, "day_days") ?? 730} days"),
            Tier("month", "Per month", "always"),
        };
        NetworkSeenTiles.ItemsSource = new[]
        {
            Tile($"{Long(store, "apps") ?? 0:N0}", "programs"),
            Tile($"{Long(store, "hosts") ?? 0:N0}", "hosts"),
            Tile($"{Long(store, "names") ?? 0:N0}", "host names"),
        };

        NetworkProtectMessage.Visibility = Visibility.Collapsed;
        if (protect is { } p)
        {
            int Count(string name) => p.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.GetArrayLength() : 0;
            int kept = p.TryGetProperty("extra", out var extra) && extra.ValueKind == JsonValueKind.Array ? extra.EnumerateArray().Count(r => Text(r, "origin")?.StartsWith("migration:", StringComparison.Ordinal) == true) : 0;
            bool on = Child(p, "on").ValueKind == JsonValueKind.True;
            NetworkProtectChips.ItemsSource = new[] { new ServiceChip(on ? "On" : "Off", on ? accent : null) };
            NetworkProtectTiles.ItemsSource = new[]
            {
                Tile($"{Count("rules"):N0}", "programs blocked"),
                Tile($"{kept:N0}", "rules kept from GlassWire"),
                Tile($"{Count("folders"):N0}", "blocked folders"),
            };
        }
        else
        {
            NetworkProtectChips.ItemsSource = null; NetworkProtectTiles.ItemsSource = null;
            if (protectFailure != null) { NetworkProtectMessage.Text = protectFailure; NetworkProtectMessage.Visibility = Visibility.Visible; }
        }
        NetworkMovePanel.Visibility = Visibility.Collapsed;
        if (moves is { } m && m.TryGetProperty("migrations", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0)
        {
            var move = list[0];
            NetworkMoveWhen.Text = Time(move, "at") is { } at ? at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : "The last move";
            NetworkMoveCounts.Text = $"{Long(move, "removed") ?? 0:N0} Windows Firewall rules removed · {Long(move, "created") ?? 0:N0} Pathweft rules created";
            bool undone = Child(move, "undone").ValueKind == JsonValueKind.True, undo = Child(move, "undo_available").ValueKind == JsonValueKind.True;
            NetworkMoveChips.ItemsSource = new[] { new ServiceChip(undone ? "Undone" : undo ? "Undo available" : "No Undo", undone || undo ? null : caution) };
            NetworkMovePanel.Visibility = Visibility.Visible;
        }
        NetworkServiceDetails.Visibility = Visibility.Visible;
        NetworkServiceActionStatus.Text = action ?? "";
    }

    static string Short(string label) =>
        DateTimeOffset.TryParse(label, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToLocalTime().ToString("d", CultureInfo.CurrentCulture)
        : label.Length == 8 && DateTime.TryParseExact(label, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("d", CultureInfo.CurrentCulture)
        : label.Length == 6 && DateTime.TryParseExact(label, "yyyyMM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var mo) ? mo.ToString("Y", CultureInfo.CurrentCulture)
        : label;

    async void NetworkServiceRefresh_Click(object sender, RoutedEventArgs e) => await RefreshNetworkService();

    void NetworkServiceOpen_Click(object sender, RoutedEventArgs e)
    {
        if (!main.NetworkMode) main.NetworkCommand.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        main.Activate();
    }

    // CONTENT-03 from Services: add a folder whose contents become searchable, as the folder's Index contents button does.
    async void ContentScopeAdd_Click(object sender, RoutedEventArgs e)
    {
        var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Index the contents of a folder", Multiselect = false };
        if (pick.ShowDialog(this) != true) return;
        await AddContentScope(Path.GetFullPath(pick.FolderName));
    }

    internal async Task AddContentScope(string folder)
    {
        IndexActionStatus.Text = "Working…";
        try { await ContentIndexing.Enable(folder); await RefreshIndex($"Indexing the contents of {folder}. Its files become searchable with content:word as they are read."); }
        catch (InvalidOperationException ex) { IndexActionStatus.Text = ex.Message; }
    }

    // The page as shown, one line per section: chips, tiles as "value label (detail)", the database, history rows and the last move.
    internal string ServicesTextForVerification()
    {
        static string Chips(System.Windows.Controls.ItemsControl c) => string.Join(" · ", (c.ItemsSource as IEnumerable<ServiceChip> ?? Array.Empty<ServiceChip>()).Select(x => x.Text));
        static string Tiles(System.Windows.Controls.ItemsControl c) => string.Join(" · ", (c.ItemsSource as IEnumerable<ServiceTile> ?? Array.Empty<ServiceTile>()).Select(t => t.Value + " " + t.Label + (string.IsNullOrEmpty(t.Detail) ? "" : " (" + t.Detail + ")")));
        var lines = new List<string> { "Index: " + Chips(IndexChips) + (IndexTiles.Visibility == Visibility.Visible ? " · " + Tiles(IndexTiles) : " · " + IndexStatus.Text), "Network monitor: " + Chips(NetworkServiceChips) };
        if (NetworkServiceStatus.Visibility == Visibility.Visible) lines.Add(NetworkServiceStatus.Text);
        if (NetworkServiceDetails.Visibility == Visibility.Visible)
        {
            lines.Add("Capture: " + Tiles(NetworkCaptureTiles));
            lines.Add(NetworkWritingHeading.Text + ": " + Tiles(NetworkWritingTiles));
            lines.Add($"Database: {NetworkDatabaseUsed.Text} {NetworkDatabaseLimit.Text} · bar {NetworkDatabaseBar.Value:0.###} · {Tiles(NetworkDatabaseTiles)}");
            lines.Add("History: " + string.Join(" · ", (NetworkHistoryRows.ItemsSource as IEnumerable<ServiceHistoryRow> ?? Array.Empty<ServiceHistoryRow>()).Select(r => $"{r.Level} since {r.Since} kept {r.Kept}")));
            lines.Add("Seen: " + Tiles(NetworkSeenTiles));
            lines.Add("Protect: " + Chips(NetworkProtectChips) + " · " + Tiles(NetworkProtectTiles) + (NetworkProtectMessage.Visibility == Visibility.Visible ? NetworkProtectMessage.Text : ""));
            if (NetworkMovePanel.Visibility == Visibility.Visible) lines.Add($"GlassWire move: {NetworkMoveWhen.Text} · {NetworkMoveCounts.Text} · {Chips(NetworkMoveChips)}");
        }
        return string.Join("\n", lines);
    }
}
