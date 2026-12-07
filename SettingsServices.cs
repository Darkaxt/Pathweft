using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using FileExplorer.Search;

namespace FileExplorer;

// SERVICES-01: Settings > Services, the index and network monitor services' state, metrics and settings in one place.
public partial class SettingsWindow
{
    internal sealed record ServiceFact(string Label, string Value);
    internal const string NetworkServiceName = "PathweftNetwork";
    internal NetworkClient ServicesNetwork = NetworkClient.Shared;
    int networkServiceRefresh;

    internal async Task RefreshServices()
    {
        await Task.WhenAll(RefreshIndex(), RefreshNetworkService());
    }

    async void ServicesRefresh_Click(object sender, RoutedEventArgs e) => await RefreshServices();

    void OpenServices_Click(object sender, RoutedEventArgs e) => ShowServices();

    internal void ShowServices()
    {
        foreach (System.Windows.Controls.ListBoxItem item in SettingsCategories.Items)
            if (ReferenceEquals(item.Tag, ServicesCard)) { SettingsCategories.SelectedItem = item; return; }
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

    internal async Task RefreshNetworkService(string action = null)
    {
        int generation = ++networkServiceRefresh;
        NetworkServiceStatus.Text = "Reading the network monitor's status…";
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
        var facts = new List<ServiceFact>();
        if (health is not { } h)
        {
            NetworkServiceStatus.Text = state switch
            {
                "Not installed" => "Not installed. The Network view, its widgets and Protect need it; Pathweft's setup installs it.",
                "Running" => "Running, but not answering" + ((failure ?? ServicesNetwork.LastError) is { Length: > 0 } why ? ": " + why : "."),
                _ => state + ". The Network view shows no traffic until it runs again.",
            };
            NetworkServiceFacts.ItemsSource = null;
            NetworkServiceActionStatus.Text = action ?? "";
            return;
        }
        var memory = ServicesNetwork == NetworkClient.Shared ? ProcessMemory("pathweft-netd") : null;
        var runtime = Child(h, "runtime"); var session = Child(runtime, "session"); var writer = Child(runtime, "writer");
        bool capturing = Child(session, "running").ValueKind == JsonValueKind.True;
        NetworkServiceStatus.Text = $"Running · {(capturing ? "recording" : "not recording")}" + (memory != null ? " · " + memory : "");

        var capture = new List<string> { capturing ? "Recording" : "Not recording" };
        if (Long(session, "callbacks") is long events) capture.Add($"{events:N0} events");
        if (Long(session, "callback_max_us") is long slowest) capture.Add($"slowest {slowest:N0} µs");
        if (Long(session, "delivery_lag_max_ms") is long lag) capture.Add($"delivery lag up to {lag:N0} ms");
        var losses = Child(session, "losses");
        long lost = (Long(losses, "events") ?? 0) + (Long(losses, "realtime_buffers") ?? 0) + (Long(losses, "log_buffers") ?? 0);
        capture.Add(lost == 0 ? "nothing lost" : $"{lost:N0} lost");
        facts.Add(new("Capture", string.Join(" · ", capture)));

        var write = new List<string>();
        write.Add(Time(writer, "last_write") is { } last ? "last write " + Ago(last) : "nothing written yet");
        if (Long(writer, "rows_written") is long rows) write.Add($"{rows:N0} rows since the service started");
        if (Long(runtime, "pending_rows") is long pending) write.Add($"{pending:N0} waiting");
        long errors = Long(writer, "errors") ?? 0;
        write.Add(errors == 0 ? "no errors" : $"{errors:N0} errors, last: {Text(writer, "last_error")}");
        facts.Add(new("Writing", string.Join(" · ", write)));

        var store = Child(h, "store"); var retention = Child(h, "retention");
        var size = new List<string>();
        if (Long(store, "used_bytes") is long used) size.Add(MainWindow.Fmt(used) + " used");
        if (Long(store, "file_bytes") is long file) size.Add(MainWindow.Fmt(file) + " on disk");
        if (Long(store, "bytes_per_day_estimate") is long perDay) size.Add("about " + MainWindow.Fmt(perDay) + " a day");
        if (Long(retention, "size_cap_mb") is long cap) size.Add($"limit {MainWindow.Fmt(cap * 1024 * 1024)}");
        facts.Add(new("Database", string.Join(" · ", size)));

        var tiers = Child(store, "tiers");
        string Tier(string tier, string label, string kept)
        {
            var t = Child(tiers, tier); string from = Text(t, "from");
            return from == null ? $"{label}: none yet ({kept})" : $"{label} since {Short(from)} ({kept})";
        }
        facts.Add(new("History", string.Join(" · ", new[]
        {
            Tier("fine", "each connection", $"kept {Long(retention, "fine_days") ?? 14} days"),
            Tier("minute", "per minute", $"kept {Long(retention, "minute_hours") ?? 48} hours"),
            Tier("hour", "per hour", $"kept {Long(retention, "hour_days") ?? 90} days"),
            Tier("day", "per day", $"kept {Long(retention, "day_days") ?? 730} days"),
            Tier("month", "per month", "kept"),
        })));
        facts.Add(new("Seen", $"{Long(store, "apps") ?? 0:N0} programs · {Long(store, "hosts") ?? 0:N0} hosts · {Long(store, "names") ?? 0:N0} host names"));

        if (protect is { } p)
        {
            int Count(string name) => p.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.GetArrayLength() : 0;
            int kept = p.TryGetProperty("extra", out var extra) && extra.ValueKind == JsonValueKind.Array ? extra.EnumerateArray().Count(r => Text(r, "origin")?.StartsWith("migration:", StringComparison.Ordinal) == true) : 0;
            bool on = Child(p, "on").ValueKind == JsonValueKind.True;
            facts.Add(new("Protect", $"{(on ? "On" : "Off")} · {Count("rules"):N0} programs blocked · {kept:N0} rules kept from GlassWire · {Count("folders"):N0} blocked folders"));
        }
        else if (protectFailure != null) facts.Add(new("Protect", protectFailure));
        if (moves is { } m && m.TryGetProperty("migrations", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0)
        {
            var move = list[0];
            var parts = new List<string>();
            parts.Add(Time(move, "at") is { } at ? at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : "the last move");
            parts.Add($"{Long(move, "removed") ?? 0:N0} removed, {Long(move, "created") ?? 0:N0} created");
            parts.Add(Child(move, "undone").ValueKind == JsonValueKind.True ? "undone" : Child(move, "undo_available").ValueKind == JsonValueKind.True ? "Undo available" : "no Undo");
            facts.Add(new("GlassWire move", string.Join(" · ", parts)));
        }
        NetworkServiceFacts.ItemsSource = facts;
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

    internal string ServicesTextForVerification() =>
        string.Join("\n", new[] { IndexStatus.Text, NetworkServiceStatus.Text }
            .Concat((NetworkServiceFacts.ItemsSource as IEnumerable<ServiceFact> ?? []).Select(f => f.Label + ": " + f.Value)));
}
