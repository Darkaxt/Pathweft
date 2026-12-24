#if DEBUG
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer;

// NET-82, NET-89, NET-90, NET-97 checks for NetworkAlertsPage against a minimal fake pipe service.
internal static class NetworkAlertsPageVerification
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    internal static async Task Run(Action<bool, string> check)
    {
        var prefs = NetworkPrefs.Shared;
        bool origPlanOn = prefs.Plan.On;
        double origLimit = prefs.Plan.LimitGb;
        int origStartDay = prefs.Plan.StartDay;
        string origWarn75 = prefs.Plan.Warned75;
        string origWarn100 = prefs.Plan.Warned100;
        bool origWhileAway = prefs.WhileAway;
        var origNotify = prefs.Notify.ToArray();

        string pipeName = "Pathweft.AlertsVerify." + Guid.NewGuid().ToString("N");
        var fake = new FakeOptionsService(pipeName);
        using var stop = new CancellationTokenSource();
        var serving = fake.ServeAsync(stop.Token);
        using var client = new NetworkClient(pipeName);

        try
        {
            var page = new NetworkAlertsPage(client);
            await page.RefreshAsync().WaitAsync(Timeout);

            var expectedKinds = NetworkEvent.Kinds.Where(k => !k.Always).Select(k => k.Id).ToArray();
            var switches = page.KindSwitchesForVerification;
            check(expectedKinds.All(id => switches.ContainsKey(id) && switches[id].IsChecked == false),
                "NetworkAlertsPage creates a switch for every non-Always kind and starts each off");
            check(expectedKinds.All(id => page.KindDetailsForVerification(id).Visibility == Visibility.Collapsed),
                "NetworkAlertsPage hides the notification box while its kind is off");

            // Switching one kind on sends only that kind and reveals its notification box.
            switches["device"].IsChecked = true;
            switches["device"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await page.PendingWorkForVerification.WaitAsync(Timeout);

            var setReq = fake.Requests.LastOrDefault(r => (string)r["op"] == "options_set");
            var alertsObj = setReq?["alerts"] as JsonObject;
            check(alertsObj != null && alertsObj.Count == 1 && alertsObj["device"]?.GetValue<bool>() == true,
                "NetworkAlertsPage sends only the changed kind in options_set");
            check(switches["device"].IsChecked == true
                && page.KindDetailsForVerification("device").Visibility == Visibility.Visible
                && page.KindDetailsForVerification("firewall").Visibility == Visibility.Collapsed,
                "NetworkAlertsPage shows the notification box only while its kind is on");

            // A refused change puts the switch back and shows the service's error text.
            fake.RefuseNextError = "alert change refused for test";
            switches["firewall"].IsChecked = true;
            switches["firewall"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await page.PendingWorkForVerification.WaitAsync(Timeout);
            check(switches["firewall"].IsChecked == false && page.ProblemTextForVerification.Contains("alert change refused for test"),
                "NetworkAlertsPage reverts a refused switch and shows the service error text");

            // Wrong plan limit is not saved and shows the hint; sections 3 & 4 work even when service is absent.
            prefs.Plan.On = true;
            prefs.Plan.LimitGb = 250;
            prefs.Plan.Warned75 = "2026-12-01";
            prefs.Plan.Warned100 = "2026-12-01";
            prefs.Save();

            page.PlanLimitBoxForVerification.Text = "not-a-number";
            page.CommitPlanLimitForVerification();
            check(prefs.Plan.LimitGb == 250 && page.PlanLimitErrorShownForVerification && page.PlanLimitBoxForVerification.Text == "not-a-number",
                "NetworkAlertsPage rejects a non-numeric data plan limit without saving it");

            page.PlanLimitBoxForVerification.Text = "0";
            page.CommitPlanLimitForVerification();
            check(prefs.Plan.LimitGb == 250 && page.PlanLimitErrorShownForVerification,
                "NetworkAlertsPage rejects a zero data plan limit without saving it");

            // Absent service disables section 1 and 2 switches and reports why; sections 3 and 4 stay enabled.
            using var absentClient = new NetworkClient("Pathweft.AlertsVerify.Absent." + Guid.NewGuid().ToString("N"));
            var absentPage = new NetworkAlertsPage(absentClient);
            await absentPage.RefreshAsync().WaitAsync(Timeout);
            check(expectedKinds.All(id => !absentPage.KindSwitchesForVerification[id].IsEnabled)
                && !absentPage.EventLogSwitchForVerification.IsEnabled
                && !string.IsNullOrEmpty(absentPage.ProblemTextForVerification)
                && absentPage.PlanOnSwitchForVerification.IsEnabled
                && absentPage.WhileAwaySwitchForVerification.IsEnabled,
                "NetworkAlertsPage disables service switches when the service is absent while keeping plan and while-away enabled");
        }
        finally
        {
            stop.Cancel();
            try { await serving.WaitAsync(TimeSpan.FromSeconds(2)); } catch (Exception) { }
            prefs.Plan.On = origPlanOn;
            prefs.Plan.LimitGb = origLimit;
            prefs.Plan.StartDay = origStartDay;
            prefs.Plan.Warned75 = origWarn75;
            prefs.Plan.Warned100 = origWarn100;
            prefs.WhileAway = origWhileAway;
            prefs.Notify.Clear();
            foreach (string id in origNotify) prefs.Notify.Add(id);
            prefs.Save();
        }
    }

    sealed class FakeOptionsService(string pipeName)
    {
        readonly HashSet<string> alerts = new(StringComparer.Ordinal);
        bool eventLog;
        internal readonly ConcurrentQueue<JsonObject> Requests = new();
        internal string RefuseNextError;

        internal async Task ServeAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                try { await server.WaitForConnectionAsync(token).ConfigureAwait(false); }
                catch (OperationCanceledException) { server.Dispose(); return; }
                _ = Task.Run(async () =>
                {
                    using (server)
                    using (var reader = new StreamReader(server, new UTF8Encoding(false), false, 1 << 16, true))
                    {
                        try
                        {
                            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
                            {
                                var req = JsonNode.Parse(line)!.AsObject();
                                Requests.Enqueue(req);
                                string reply = Handle(req);
                                var bytes = Encoding.UTF8.GetBytes(reply + "\n");
                                await server.WriteAsync(bytes, token).ConfigureAwait(false);
                                await server.FlushAsync(token).ConfigureAwait(false);
                            }
                        }
                        catch (Exception error) when (error is IOException or OperationCanceledException) { }
                    }
                });
            }
        }

        string Handle(JsonObject req)
        {
            string op = (string)req["op"];
            if (op == "options_set")
            {
                if (RefuseNextError is { } err)
                {
                    RefuseNextError = null;
                    return JsonSerializer.Serialize(new { v = 1, ok = false, error = err });
                }
                if (req["alerts"] is JsonObject map)
                {
                    foreach (var kv in map)
                    {
                        if (kv.Value?.GetValue<bool>() == true) alerts.Add(kv.Key);
                        else alerts.Remove(kv.Key);
                    }
                }
                if (req["event_log"] is { } ev) eventLog = ev.GetValue<bool>();
            }
            return JsonSerializer.Serialize(new
            {
                v = 1,
                ok = true,
                options = new
                {
                    alerts = alerts.ToArray(),
                    event_log = eventLog,
                    excluded_apps = Array.Empty<long>(),
                    exclude_local = false
                },
                problems = new Dictionary<string, string>()
            });
        }
    }
}
#endif
