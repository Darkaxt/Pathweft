using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FileExplorer;

// NET-80 to NET-90, NET-97: every 20 seconds, whether or not the Network view shows: the service's events and their
// notifications, and what only the signed-in user's own program can see (the proxy, the data plan, the downloaded list).
internal sealed partial class PerformancePanel
{
    static readonly TimeSpan OptionsKept = TimeSpan.FromMinutes(10), PlanKept = TimeSpan.FromMinutes(5), OldServiceQuiet = TimeSpan.FromMinutes(5);
    // A connection of its own: a download or a slow graph must not hold up the events, nor they the graph.
    NetworkClient alertsReader;
    NetworkClient AlertsReader
    {
        get
        {
            if (alertsReader?.PipeName == networkClient.PipeName) return alertsReader;
            alertsReader?.Dispose(); return alertsReader = new(networkClient.PipeName);
        }
    }
    readonly DispatcherTimer networkAlertTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    readonly CancellationTokenSource networkAlertsStop = new();
    NetworkOptions networkOptions;
    DateTimeOffset networkOptionsAt, networkAlertsQuietUntil, networkPlanAt;
    bool networkOptionsStale = true, networkAlertChecking, networkAlertAgain;
    Task networkAlertCheck = Task.CompletedTask;
    long networkUnread, networkUnreadWarnings, networkEventsTotal, networkNewestEvent;
    DataPlanState networkPlanState;

    void BuildNetworkAlerts()
    {
        networkAlertTimer.Tick += (_, _) => CheckNetworkAlerts();
        Loaded += (_, _) => { if (AutomaticNetworkDigest && !disposed) networkAlertTimer.Start(); };
        NetworkPrefs.Changed += NetworkChoicesChanged;
        NetworkOptions.Changed += NetworkChoicesChanged;
        NetworkRecordingPage.HistoryCleared += NetworkHistoryCleared;
        VirusTotalRunner.Shared.Found += NetworkVirusTotalFound;
    }

    void StopNetworkAlerts()
    {
        networkAlertTimer.Stop(); networkMiniTimer.Stop(); networkAlertsStop.Cancel();
        NetworkPrefs.Changed -= NetworkChoicesChanged;
        NetworkOptions.Changed -= NetworkChoicesChanged;
        NetworkRecordingPage.HistoryCleared -= NetworkHistoryCleared;
        VirusTotalRunner.Shared.Found -= NetworkVirusTotalFound;
        VirusTotalRunner.Shared.Cancel();
        NetworkMiniWindow.CloseForShutdown();
    }

    internal bool NetworkAlertOn(string kind) => networkOptions?.Alerts.Contains(kind) == true;

    // An event Pathweft found itself. False: the service did not store it (absent, refused, or the kind is off).
    internal async Task<bool> AddNetworkEventAsync(string kind, bool warning, string subject, object detail)
    {
        try
        {
            var answer = await AlertsReader.RequestAsync("event_add", new { kind, severity = warning ? "warning" : "notice", subject, detail }, networkAlertsStop.Token);
            return answer is { } a && a.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number;
        }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException or ObjectDisposedException) { return false; }
    }

    // A choice in Settings: read again and look at once. May come from any thread.
    void NetworkChoicesChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (disposed) return;
        networkOptionsStale = true; networkAlertsQuietUntil = default; networkPlanAt = default;
        ApplyScannerSchedule();
        if (AutomaticNetworkDigest) CheckNetworkAlerts();
    });

    void NetworkHistoryCleared() => Dispatcher.BeginInvoke(() =>
    {
        if (disposed) return;
        networkEarliest = null; networkHoverCache.Clear(); networkHistory.Clear(); networkChangedAt = default; networkPlanAt = default; protectHostCache.Clear();
        LoadNetwork(); LoadProtect();
        if (AutomaticNetworkDigest) CheckNetworkAlerts();
    });

    void NetworkVirusTotalFound(VirusTotalResult result) => Dispatcher.BeginInvoke(() =>
    {
        if (!disposed) NetworkNotice?.Invoke($"VirusTotal: {Path.GetFileName(result.Path)}, which starts with Windows: {result.Summary}. Nothing was changed.");
    });

    void CheckNetworkAlerts()
    {
        if (disposed) return;
        if (networkAlertChecking) { networkAlertAgain |= networkOptionsStale; return; }
        if (DateTimeOffset.UtcNow < networkAlertsQuietUntil) return;
        networkAlertChecking = true; networkAlertCheck = CheckNetworkAlertsAsync(networkAlertsStop.Token);
    }

    async Task CheckNetworkAlertsAsync(CancellationToken token)
    {
        try
        {
            do { networkAlertAgain = false; await CheckNetworkAlertsOnceAsync(token); }
            while (networkAlertAgain && !token.IsCancellationRequested);
        }
        catch (OperationCanceledException) { }
        finally { networkAlertChecking = false; }
    }

    async Task CheckNetworkAlertsOnceAsync(CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow; var prefs = NetworkPrefs.Shared;
        if (networkOptions == null || networkOptionsStale || now - networkOptionsAt > OptionsKept)
        {
            networkOptionsStale = false;
            NetworkOptions read = null;
            try { read = await NetworkOptions.ReadAsync(AlertsReader, token); }
            // An older service does not know the call: ask rarely.
            catch (InvalidOperationException) { if (networkOptions == null) networkAlertsQuietUntil = now + OldServiceQuiet; }
            if (token.IsCancellationRequested) return;
            if (read == null) { networkOptionsStale = true; return; }
            networkOptions = read; networkOptionsAt = now;
            ApplyScannerSchedule();
        }
        // One part that fails does not keep the others from running; it is tried again next time.
        foreach (var part in new Func<Task>[] { () => ReportProxyAsync(prefs), () => ReportDataPlanAsync(prefs, now, token), () => ReadNetworkEventsAsync(prefs, now, token), () => ReadNetworkModesAsync(token) })
        {
            try { await part(); }
            catch (InvalidOperationException) { }
            if (token.IsCancellationRequested) return;
        }
        ShowNetworkHeading();
        if (prefs.VirusTotal) _ = VirusTotalRunner.Shared.CheckAsync(false, token);
        await RefreshSuspiciousAsync(prefs, now, token);
    }

    async Task ReadNetworkEventsAsync(NetworkPrefs prefs, DateTimeOffset now, CancellationToken token)
    {
        if (await AlertsReader.RequestAsync("events", new { limit = 200 }, token) is not { } answer || token.IsCancellationRequested) return;
        var events = NetworkEvent.Parse(answer);
        networkUnread = NetworkTraffic.Long(answer, "unread"); networkUnreadWarnings = NetworkTraffic.Long(answer, "unread_warnings"); networkEventsTotal = NetworkTraffic.Long(answer, "total");
        networkNewestEvent = events.Length == 0 ? 0 : events.Max(e => e.Id);
        networkInbox?.Hint(networkUnread, networkEventsTotal, networkNewestEvent);
        // The first look only notes where the list stands.
        if (prefs.NotifiedThrough < 0) { prefs.NotifiedThrough = networkNewestEvent; prefs.Save(false); return; }
        var fresh = events.Where(e => e.Id > prefs.NotifiedThrough).ToArray();
        if (fresh.Length == 0) return;
        prefs.NotifiedThrough = networkNewestEvent; prefs.Save(false);
        var quiet = networkDigestState ??= NetworkDigestState.Load();
        var tell = fresh.Where(e => !e.Read && (prefs.Notify.Contains(e.Kind) || NetworkEvent.Kinds.Any(k => k.Id == e.Kind && k.Always)) && !quiet.Quiet((e.Path ?? "").ToLowerInvariant(), now)).ToArray();
        if (tell.Length > 0) NetworkNotice?.Invoke(NoticeText(tell, fresh.Length >= 200));
    }

    internal static string NoticeText(NetworkEvent[] events, bool more = false) => events.Length == 1
        ? $"Network: {events[0].Title}.{(events[0].Text2.Length > 0 ? " " + events[0].Text2 : "")}"
        : $"Network: {events.Length:N0}{(more ? " or more" : "")} events ({string.Join("; ", events.Take(3).Select(e => e.Title))}{(events.Length > 3 ? "; …" : "")}).";

    // NET-86: the signed-in user's proxy setting, which the service cannot see. Read only, and only while the alert is on.
    async Task ReportProxyAsync(NetworkPrefs prefs)
    {
        if (!NetworkAlertOn("connection"))
        {
            if (prefs.Proxy != null) { prefs.Proxy = null; prefs.Save(false); }
            return;
        }
        string current = ProxySource(), old = prefs.Proxy;
        if (current == null || current == old) return;
        if (old == null || await AddNetworkEventAsync("connection", false, "proxy|" + current, new { what = "proxy", old, @new = current })) { prefs.Proxy = current; prefs.Save(false); }
    }

    internal static Func<string> ProxySource = ReadProxy;
    // "" without a proxy, null when it cannot be read.
    static string ReadProxy()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key == null) return "";
            return ProxyText(key.GetValue("ProxyEnable") is int on && on != 0, key.GetValue("ProxyServer") as string, key.GetValue("AutoConfigURL") as string);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }
    // A name and password in front of an address are not kept.
    internal static string ProxyText(bool on, string server, string script)
    {
        static string Clean(string text) => string.Join(";", (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(part =>
        {
            int at = part.LastIndexOf('@'); if (at < 0) return part;
            int from = part.IndexOf("://", StringComparison.Ordinal) is var s and >= 0 ? s + 3 : part.IndexOf('=') + 1;
            return from <= at ? part[..from] + part[(at + 1)..] : part;
        }));
        var parts = new List<string>();
        if (on && !string.IsNullOrWhiteSpace(server)) parts.Add(Clean(server));
        if (!string.IsNullOrWhiteSpace(script)) parts.Add("script " + Clean(script));
        return string.Join(" · ", parts);
    }

    // NET-89: downloaded only while the owner uses the list and its alert is on; once a day.
    async Task RefreshSuspiciousAsync(NetworkPrefs prefs, DateTimeOffset now, CancellationToken token)
    {
        if (!prefs.SuspiciousList || !NetworkAlertOn("suspicious_host")) return;
        // The service lost the list (a new installation): do not wait for tomorrow.
        if (networkOptions.Suspicious == null) prefs.SuspiciousChecked = 0;
        long before = prefs.SuspiciousChecked;
        await SuspiciousList.RefreshAsync(AlertsReader, prefs, now, token);
        if (prefs.SuspiciousChecked != before && prefs.SuspiciousChecked > 0) networkOptionsStale = true;
    }

    // NET-97: the traffic of the plan's period, from the service's daily totals by kind of network.
    async Task ReportDataPlanAsync(NetworkPrefs prefs, DateTimeOffset now, CancellationToken token)
    {
        var plan = prefs.Plan;
        if (!plan.On) { networkPlanState = null; return; }
        if (now - networkPlanAt < PlanKept) return;
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        var from = new DateTimeOffset(DataPlan.Period(today, plan.StartDay).From.ToDateTime(TimeOnly.MinValue));
        if (await AlertsReader.RequestAsync("hosts", new { start = from.ToUnixTimeSeconds(), end = now.ToUnixTimeSeconds(), limit = 1 }, token) is not { } answer || token.IsCancellationRequested) return;
        networkPlanAt = now;
        var state = networkPlanState = DataPlan.State(plan, DataPlan.Used(plan, answer), today);
        foreach (int percent in DataPlan.Due(plan, state))
        {
            if (!await AddNetworkEventAsync("data_plan", percent >= 100, $"plan|{state.From:yyyy-MM-dd}|{percent}",
                new { percent, used = PlanGb(state.Used), limit = PlanGb(state.LimitBytes), from = state.From.ToString("d", CultureInfo.CurrentCulture) })) continue;
            DataPlan.Mark(plan, state, percent); prefs.Save(false);
        }
    }
    // Providers sell gigabytes of 1000 megabytes.
    internal static string PlanGb(long bytes) => (bytes / 1e9).ToString(bytes >= 10_000_000_000 ? "N0" : "0.#", CultureInfo.CurrentCulture) + " GB";

#if DEBUG
    internal async Task NetworkAlertsCheckNowForVerification()
    {
        await networkAlertCheck; networkOptionsStale = true; networkAlertsQuietUntil = default; networkPlanAt = default;
        CheckNetworkAlerts(); await networkAlertCheck;
    }
    internal (long Unread, long Total) NetworkEventCountsForVerification => (networkUnread, networkEventsTotal);
    internal DataPlanState NetworkPlanForVerification => networkPlanState;
    internal void ResetNetworkAlertsForVerification()
    {
        networkOptions = null; networkOptionsStale = true; networkAlertsQuietUntil = default; networkPlanAt = default; networkPlanState = null; networkModes = null;
        networkUnread = networkUnreadWarnings = networkEventsTotal = networkNewestEvent = 0; networkChanged = []; networkChangedAt = default; networkLeftOut = null;
        ShowNetworkHeading(); ShowNetworkModes();
    }
#endif
}
