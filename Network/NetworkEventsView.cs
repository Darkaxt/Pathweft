using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FileExplorer;

// What the Network view does with the new answers: the page of events, "program changed" pins on the graph, what is
// left out of the recording, and the figures of the small graph window (NET-81, NET-83, NET-91, NET-96).
internal sealed partial class PerformancePanel
{
    NetworkInbox networkInbox;

    NetworkInbox EventsPage()
    {
        if (networkInbox != null) return networkInbox;
        networkInbox = new NetworkInbox(() => AlertsReader) { Margin = new(0, 10, 0, 0) };
        networkInbox.Open += OpenNetworkEvent;
        networkInbox.Changed += () => { if (!disposed) CheckNetworkAlertsSoon(); };
        return networkInbox;
    }

    // The bell follows a change in the list at once, also when a look is running.
    void CheckNetworkAlertsSoon() { networkAlertAgain = networkAlertChecking; CheckNetworkAlerts(); }

    // An event goes to where it can be looked at: a waiting program to Protect, a device to the scanner, the rest to its half hour before and after.
    void OpenNetworkEvent(NetworkEvent e)
    {
        if (e.Kind == "ask_connect") { OpenNetworkTab(1); return; }
        if (e.Kind == "device") { OpenNetworkTab(2); return; }
        var app = e.App is { } id ? networkIdentities.FirstOrDefault(i => i.Id == id) : null;
        ShowNetworkPeriod(e.Time.AddMinutes(-30), e.Last.AddMinutes(30), e.App, app?.Name ?? e.Program, app?.Kind);
        OpenNetworkTab(0);
    }

    // NET-83: pins of changed programs, beside those of first activity.
    NetworkEvent[] networkChanged = [];
    DateTimeOffset networkChangedAt;
    async Task<NetworkChart.Pin[]> ChangedPinsAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken token)
    {
        if (networkOptions == null) return []; // an older service, or not known yet
        if (DateTimeOffset.UtcNow - networkChangedAt >= TimeSpan.FromMinutes(1))
        {
            try
            {
                if (await networkClient.RequestAsync("events", new { kinds = new[] { "app_changed" }, limit = 1000 }, token) is { } answer) { networkChanged = NetworkEvent.Parse(answer); networkChangedAt = DateTimeOffset.UtcNow; }
            }
            catch (InvalidOperationException) { }
        }
        return networkChanged.Where(e => e.Time >= start && e.Time <= end && (networkApp == null || e.App == networkApp))
            .Select(e => new NetworkChart.Pin(e.Time, string.IsNullOrEmpty(e.Program) ? "A program" : e.Program, e.Path, null, false, e.Title, e.Text2)).ToArray();
    }

    // NET-100: marks of finished downloads. The graph does not wait for a service that is slow to answer; it is asked again a minute later.
    const string DownloadsProgram = "pathweft-downloadd.exe";
    FinishedDownload[] networkFinished = [];
    DateTimeOffset networkFinishedFrom;
    async Task<NetworkChart.Pin[]> FinishedPinsAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken token)
    {
        if (networkApp is { } id && !string.Equals(System.IO.Path.GetFileName(networkIdentities.FirstOrDefault(i => i.Id == id)?.Path), DownloadsProgram, StringComparison.OrdinalIgnoreCase)) return [];
        if (DateTimeOffset.UtcNow >= networkFinishedFrom)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(1));
            var now = await DownloadsClientInstance.FinishedAsync(start, limit.Token);
            if (token.IsCancellationRequested) return [];
            if (now == null) networkFinishedFrom = DateTimeOffset.UtcNow.AddMinutes(1);
            networkFinished = FinishedDownload.Grouped(now ?? []);
        }
        return networkFinished.Where(f => f.Time >= start && f.Time <= end)
            .Select(f => new NetworkChart.Pin(f.Time, f.Name, null, null, true, "Download finished", (f.Size > 0 ? MainWindow.Fmt(f.Size) + ", in " : "In ") + f.Dir, Download: true)).ToArray();
    }

    // NET-91: what the service was told not to record.
    sealed record LeftOut(long[] Apps, bool Local);
    LeftOut networkLeftOut;
    void ReadLeftOut(JsonElement usage)
    {
        if (!usage.TryGetProperty("left_out", out var o) || o.ValueKind != JsonValueKind.Object) { networkLeftOut = null; return; }
        networkLeftOut = new(o.TryGetProperty("apps", out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetInt64()).ToArray() : [], o.TryGetProperty("local", out var l) && l.ValueKind == JsonValueKind.True);
    }
    string LeftOutText()
    {
        if (networkLeftOut is not { } left) return null;
        var parts = left.Apps.Select(id => networkIdentities.FirstOrDefault(i => i.Id == id)?.Name ?? "a program").Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (left.Local) parts.Add("the local network");
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }
    void AddLeftOutChip()
    {
        if (networkLeftOut is not { } left || LeftOutText() is not { } names) return;
        string text = string.Join(", ", new[] { left.Apps.Length == 0 ? null : left.Apps.Length == 1 ? "1 program" : $"{left.Apps.Length:N0} programs", left.Local ? "local network" : null }.Where(x => x != null));
        networkLegend.Children.Add(LegendChip("Not recorded: " + text, "TransferWarn", "Not recorded, by your choice in Settings: " + names));
    }

    // NET-96: the small window's own poll, since the view's stops when Pathweft is minimized.
    internal event Action NetworkViewRequested;
    internal void ShowTrafficMonitor() => OpenNetworkTab(0);
    readonly DispatcherTimer networkMiniTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly List<(DateTimeOffset Time, double In, double Out)> networkMiniPoints = [];
    bool networkMiniPolling;
    Task networkMiniPoll = Task.CompletedTask;

    void BuildNetworkMini()
    {
        networkMiniTimer.Tick += (_, _) => PollNetworkMini();
        Loaded += (_, _) => { if (AutomaticNetworkDigest && !disposed && NetworkPrefs.Shared.MiniOpen && NetworkMiniWindow.Current == null) OpenNetworkMini(); };
    }
    void ToggleNetworkMini()
    {
        if (NetworkMiniWindow.Current is { } open) { open.CloseByUser(); networkMiniTimer.Stop(); }
        else OpenNetworkMini();
        ShowNetworkHeading();
    }
    void OpenNetworkMini()
    {
        NetworkMiniWindow.ShowOnly(() => NetworkViewRequested?.Invoke());
        networkMiniPoints.Clear(); networkMiniTimer.Start(); PollNetworkMini(); ShowNetworkHeading();
    }
    void PollNetworkMini()
    {
        if (disposed || networkMiniPolling) return;
        if (NetworkMiniWindow.Current == null) { networkMiniTimer.Stop(); ShowNetworkHeading(); return; } // closed from its own menu
        networkMiniPolling = true; networkMiniPoll = PollNetworkMiniAsync(networkAlertsStop.Token);
    }
    async Task PollNetworkMiniAsync(CancellationToken token)
    {
        double rx = 0, tx = 0;
        try
        {
            var now = DateTimeOffset.UtcNow;
            // After a start or a sleep the last minutes come from the service.
            if (networkMiniPoints.Count == 0 || now - networkMiniPoints[^1].Time > TimeSpan.FromSeconds(15))
            {
                networkMiniPoints.Clear(); var start = now.AddMinutes(-2);
                if (await AlertsReader.RequestAsync("series", new { start = start.ToUnixTimeSeconds(), end = now.ToUnixTimeSeconds(), step = 5 }, token) is { } series && NetworkEvent.Text(series, "tier") == "fine")
                    networkMiniPoints.AddRange(NetworkChart.Buckets(series, "fine", start, now, NetworkGap.Parse(series), 5).SkipLast(1).Where(b => b.In != null && b.Out != null).Select(b => (b.Start.AddSeconds(5), b.In.Value / 5, b.Out.Value / 5)));
            }
            if (await AlertsReader.RequestAsync("live", new { seconds = 10 }, token) is { } live)
            {
                var rows = NetworkAppRow.ParseLive(live).Where(r => r.Kind != "tunnel").ToArray();
                rx = rows.Sum(r => r.InRate); tx = rows.Sum(r => r.OutRate); now = DateTimeOffset.UtcNow;
                networkMiniPoints.Add((now, rx, tx));
            }
            networkMiniPoints.RemoveAll(p => now - p.Time > TimeSpan.FromMinutes(2));
        }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException or JsonException) { }
        finally { networkMiniPolling = false; }
        if (!disposed) NetworkMiniWindow.Current?.Update(networkMiniPoints, rx, tx);
    }

#if DEBUG
    internal NetworkInbox NetworkInboxForVerification => networkInbox;
    internal void OpenNetworkEventForVerification(NetworkEvent e) => OpenNetworkEvent(e);
    internal void OpenNetworkEventsForVerification() => OpenNetworkTab(5);
    internal Task NetworkMiniPollNowForVerification() { PollNetworkMini(); return networkMiniPoll; }
#endif
}
