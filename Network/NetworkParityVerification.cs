#if DEBUG
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer;

internal sealed partial class PerformancePanel
{
    internal Task NetworkAlertCheckForVerification => networkAlertCheck;
    internal Button NetworkWallEndForVerification => networkWallBox.Children.OfType<Button>().Single();
    // The next answers come from another service: nothing of the last one is kept.
    internal void ForgetFinishedForVerification() => networkFinishedFrom = default;
    internal void ForgetNetworkForVerification() { networkIdentities = []; networkIdentitiesAt = default; networkCountryAddresses = default; networkEarliest = null; networkFilters.Clear(); networkZoom = null; networkApp = null; networkAway.Visibility = Visibility.Collapsed; networkInbox = null; ShowNetworkFilterChips(); }
    // Popups of the hidden test window stay off the desktop.
    internal void HideNetworkPopupsForVerification()
    {
        foreach (var popup in new[] { networkFilterPopup, networkMomentPopup, networkPinPopup }) popup.Opened += (_, _) => HiddenTrialPresentation.PreparePopup((FrameworkElement)popup.Child);
    }
    internal void CloseNetworkPopupsForVerification() { networkFilterPopup.IsOpen = networkMomentPopup.IsOpen = networkPinPopup.IsOpen = false; }
}

// NET-80 to NET-99 in the Network view, against a made-up service (scenario "network").
public partial class MainWindow
{
    static readonly TimeSpan ParityLimit = TimeSpan.FromSeconds(15);

    Func<Action<bool, string>, Task>[] NetworkParityParts(string root)
    {
        string pictures = Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE");
        performance.HideNetworkPopupsForVerification();
        return
        [
            c => WithParity(root, (_, service, settle) => VerifyNetworkHeading247(service, c, settle)),
            c => WithParity(root, (_, service, settle) => VerifyNetworkPlanAway247(service, c, settle)),
            c => WithParity(root, (_, service, settle) => VerifyNetworkEvents247(service, c, settle)),
            c => WithParity(root, (fake, service, settle) => VerifyNetworkFilters247(fake, service, c, settle)),
            c => WithParity(root, (fake, service, settle) => VerifyNetworkRanges247(fake, c, settle)),
            c => WithParity(root, (fake, service, settle) => VerifyNetworkModes247(fake, service, c, settle)),
            c => WithParity(root, (fake, _, settle) => VerifyNetworkMini247(fake, c)),
            c => WithParity(root, (fake, service, settle) => PictureNetworkPages247(fake, service, pictures, settle)),
            c => { NetworkPeriodText247(c); return Task.CompletedTask; },
            c => VirusTotalVerification.RunAsync(root, c), c => NetworkListPlanVerification.RunAsync(c), c => NetworkMiniVerification.RunAsync(pictures, c),
            c => NetworkAlertsPageVerification.Run(c), c => NetworkRecordingPageVerification.Run(c), c => NetworkDevicesVerification.Run(c), c => NetworkInboxVerification.Run(c), c => NetworkProtectPageVerification.Run(c),
        ];
    }

    static void DefaultNetworkPrefs()
    {
        var p = NetworkPrefs.Shared;
        p.Notify.Clear(); p.Plan = new(); p.WhileAway = false; p.LastLook = 0; p.NotifiedThrough = -1; p.Proxy = null; p.SuspiciousList = false; p.VirusTotal = false; p.MiniOpen = false; p.Save(false);
    }

    async Task WithParity(string root, Func<FakeNetworkService, NetworkParityFake, Func<Task>, Task> body)
    {
        performance.AutomaticIo = false; Settings.Stats = 2; ApplyStats(); SetSinglePane(true); SetActive(Left); await S1Verification.Navigate(Left, root);
        async Task Settle() => await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        performance.StopNetworkDigestForVerification(); DefaultNetworkPrefs();
        var fake = new FakeNetworkService("Pathweft.Network.Verify." + Guid.NewGuid().ToString("N")); var service = new NetworkParityFake(); fake.Extra = service.Answer;
        string longAgo = DateTimeOffset.UtcNow.AddDays(-40).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), now = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        void App(long id, string name, string path, string publisher) => fake.Apps.Add(new { id, key = "path:" + path, kind = "app", name, path, publisher, version = "1.0", signed = publisher != null, first_seen = longAgo, last_seen = now });
        App(24, "The curl executable", @"C:\Windows\System32\curl.exe", "Microsoft Windows");
        App(30, "Host Process for Windows Services", @"C:\Windows\System32\svchost.exe", "Microsoft Windows");
        App(32, "foreign.exe", @"C:\Tools\foreign.exe", null);
        // The scanner has no adapter here: the owner's network is never scanned.
        var adapters = PerformancePanel.ScannerAdapters; var scan = PerformancePanel.ScanSource;
        PerformancePanel.ScannerAdapters = () => []; PerformancePanel.ScanSource = (_, _) => throw new InvalidOperationException("A check tried to scan the network");
        using var stop = new CancellationTokenSource(); var serving = fake.Serve(stop.Token); using var client = new NetworkClient(fake.Name);
        try
        {
            performance.UseNetworkClientForVerification(client); performance.ForgetNetworkForVerification(); performance.ResetNetworkAlertsForVerification();
            if (!NetworkMode) { NetworkCommand.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); await paneModeWork; }
            performance.ShowTrafficMonitor(); await Settle();
            await ShowRange247("1 hour", Settle);
            await body(fake, service, Settle).WaitAsync(TimeSpan.FromSeconds(90));
        }
        finally
        {
            performance.CloseNetworkPopupsForVerification(); NetworkMiniWindow.ResetForVerification(); DefaultNetworkPrefs();
            performance.ForgetNetworkForVerification(); performance.ResetNetworkAlertsForVerification(); performance.Select(-1); await Settle();
            stop.Cancel(); await serving; performance.UseNetworkClientForVerification(NetworkClient.Shared);
            PerformancePanel.ScannerAdapters = adapters; PerformancePanel.ScanSource = scan;
        }
    }

    // Another range first, so that choosing it loads; the last load counts.
    async Task ShowRange247(string label, Func<Task> settle)
    {
        if (performance.NetworkRangeTextForVerification == label) performance.NetworkRangeForVerification("3 hours");
        performance.NetworkRangeForVerification(label); await settle(); await performance.NetworkLoadForVerification.WaitAsync(ParityLimit); await settle();
    }

    async Task VerifyNetworkHeading247(NetworkParityFake service, Action<bool, string> check, Func<Task> settle)
    {
        var notices = new List<string>(); void Notice(string text) => notices.Add(text);
        performance.NetworkNotice += Notice; var proxySource = PerformancePanel.ProxySource; int proxyReads = 0; string proxy = "proxy.example:8080";
        PerformancePanel.ProxySource = () => { proxyReads++; return proxy; };
        try
        {
            var bell = performance.NetworkBellForVerification; string Bell() => System.Windows.Automation.AutomationProperties.GetName(bell);
            service.Old = true; await performance.NetworkAlertsCheckNowForVerification();
            check(bell.Visibility != Visibility.Visible && performance.NetworkModeButtonForVerification.Visibility != Visibility.Visible && performance.NetworkAppsForVerification.Length > 0, "NET-81 a service from before the events: no bell and no mode button, the Traffic Monitor works");
            service.Old = false; performance.ResetNetworkAlertsForVerification();
            await performance.NetworkAlertsCheckNowForVerification();
            check(bell.Visibility != Visibility.Visible && !performance.NetworkPlanBoxForVerification.Shown && !performance.NetworkWallShownForVerification && proxyReads == 0, "NET-81 with everything off the heading shows no bell, plan or mode, and the proxy is not read: " + proxyReads);
            service.Alerts.Add("firewall"); service.Alerts.Add("wifi"); await performance.NetworkAlertsCheckNowForVerification();
            check(bell.Visibility == Visibility.Visible && Bell() == "Events: none unread" && notices.Count == 0, "NET-81 an alert that is on shows the bell: " + Bell());

            NetworkPrefs.Shared.Notify.Add("firewall");
            service.Add("firewall", "warning", "off", JsonNode.Parse("""{"what":"off","profiles":["Public"],"by":"C:\\Tools\\other.exe"}"""));
            await performance.NetworkAlertsCheckNowForVerification(); await performance.NetworkAlertsCheckNowForVerification();
            check(notices.Count == 1 && notices[0] == "Network: Windows Firewall was switched off. Public · by other.exe" && Bell() == "Events: 1 unread, 1 warning", "NET-82 a kind with notifications gives one notice, not a second at the next look: " + string.Join(" | ", notices) + " / " + Bell());
            service.Add("wifi", "warning", "open", JsonNode.Parse("""{"what":"open","name":"Cafe"}""")); await performance.NetworkAlertsCheckNowForVerification();
            check(notices.Count == 1 && Bell() == "Events: 2 unread, 2 warnings", "NET-82 a kind without notifications is only counted: " + Bell());
            for (int i = 0; i < 498; i++) service.Add("firewall", "notice", "rules" + i, JsonNode.Parse("""{"what":"rules","added":1,"rules":["Example"],"by":"C:\\Tools\\other.exe"}"""));
            await performance.NetworkAlertsCheckNowForVerification(); await settle();
            check(notices.Count == 2 && notices[1].StartsWith("Network: 200 or more events (") && performance.NetworkEventCountsForVerification == (500, 500) && Bell() == "Events: 500 unread, 2 warnings", "NET-81 500 events: one notice for the burst, and the bell counts all: " + notices.LastOrDefault() + " / " + Bell());
            CaptureNetwork("20-network-bell");

            service.Alerts.Add("connection"); int before = service.Events.Count; await performance.NetworkAlertsCheckNowForVerification();
            check(service.Events.Count == before && NetworkPrefs.Shared.Proxy == proxy, "NET-86 the first look only notes the proxy");
            proxy = ""; await performance.NetworkAlertsCheckNowForVerification(); await performance.NetworkAlertsCheckNowForVerification();
            var told = service.Events.Skip(before).ToArray();
            check(told.Length == 1 && told[0].Kind == "connection" && (string)told[0].Detail["old"] == "proxy.example:8080" && (string)told[0].Detail["new"] == "", "NET-86 a changed proxy is one event with the old and new value: " + told.Length);
            check(PerformancePanel.ProxyText(true, "http=name:secret@proxy.example:80;https=other.example:81", "http://name:secret@wpad.example/x.pac") == "http=proxy.example:80;https=other.example:81 · script http://wpad.example/x.pac" && PerformancePanel.ProxyText(false, "proxy.example:80", null) == "", "NET-86 a name and password in the proxy address are never kept");
        }
        finally { performance.NetworkNotice -= Notice; PerformancePanel.ProxySource = proxySource; }
    }

    async Task VerifyNetworkPlanAway247(NetworkParityFake service, Action<bool, string> check, Func<Task> settle)
    {
        var plan = NetworkPrefs.Shared.Plan; plan.On = true; plan.LimitGb = 100; service.PlanIn = 40_000_000_000; service.PlanOut = 10_000_000_000;
        await performance.NetworkAlertsCheckNowForVerification(); await settle();
        var box = performance.NetworkPlanBoxForVerification; string days = System.Text.RegularExpressions.Regex.Escape(PerformancePanel.PlanGb(50_000_000_000)) + " of " + System.Text.RegularExpressions.Regex.Escape(PerformancePanel.PlanGb(100_000_000_000)) + " · \\d+ days? left";
        check(box.Shown && System.Text.RegularExpressions.Regex.IsMatch(box.Text, "^" + days + "$") && box.Tip.Contains("Counts downloads and uploads") && service.Events.Count == 0, "NET-97 the plan bar: used, limit and days left, the local network not counted, no warning at 50 %: " + box.Text);
        service.PlanIn = 70_000_000_000; for (int i = 0; i < 2; i++) await performance.NetworkAlertsCheckNowForVerification();
        check(service.Events.Count == 1 && service.Events[0].Detail["percent"].GetValue<int>() == 75 && service.Events[0].Severity == "notice", "NET-97 75 % is one event in the period");
        CaptureNetwork("21-network-plan");
        service.PlanIn = 95_000_000_000; for (int i = 0; i < 2; i++) await performance.NetworkAlertsCheckNowForVerification();
        check(service.Events.Count == 2 && service.Events[1].Detail["percent"].GetValue<int>() == 100 && service.Events[1].Severity == "warning" && performance.NetworkPlanForVerification.Percent > 100, "NET-97 100 % is one more, a warning");
        service.LeftOutApps = [32]; service.LeftOutLocal = true; await ShowRange247("1 hour", settle); await performance.NetworkAlertsCheckNowForVerification();
        check(performance.NetworkLegendForVerification.Contains("Not recorded: 1 program, local network") && performance.NetworkPlanBoxForVerification.Tip.Contains("Not recorded and not counted: foreign.exe, the local network"), "NET-91 what is left out is said under the graph and in the plan: " + string.Join(" | ", performance.NetworkLegendForVerification));

        var prefs = NetworkPrefs.Shared; prefs.WhileAway = true; long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); prefs.LastLook = now - 1800;
        performance.LookAtNetworkForVerification(); await performance.NetworkAwayLoadForVerification.WaitAsync(ParityLimit);
        check(performance.NetworkAwayForVerification == null, "NET-97 back after half an hour: nothing is said");
        prefs.LastLook = now - 7300; performance.LookAtNetworkForVerification(); await performance.NetworkAwayLoadForVerification.WaitAsync(ParityLimit); await settle();
        string away = performance.NetworkAwayForVerification ?? "";
        check(away.StartsWith("While you were away (2 hours ") && away.Contains("2 events") && away.Contains("most by The curl executable") && prefs.LastLook >= now, "NET-97 back after two hours: what was new and what used most: " + away);
        CaptureNetwork("22-network-away");
    }

    async Task VerifyNetworkEvents247(NetworkParityFake service, Action<bool, string> check, Func<Task> settle)
    {
        var at = DateTimeOffset.UtcNow.AddMinutes(-12); service.Alerts.Add("app_changed");
        service.Add("app_changed", "notice", "24", JsonNode.Parse("""{"what":"version","old_version":"8.9.1","new_version":"8.10.0"}"""), 24, at);
        service.Add("device", "notice", "joined", JsonNode.Parse("""{"what":"joined","name":"Printer","address":"192.0.2.20"}"""));
        service.Add("ask_connect", "warning", "33", JsonNode.Parse("""{"name":"new.exe","publisher":null}"""));
        await performance.NetworkAlertsCheckNowForVerification(); await ShowRange247("1 hour", settle);
        var pin = performance.NetworkChartForVerification.Pins.SingleOrDefault(p => p.Title != null);
        check(pin.Title == "The curl executable was updated" && pin.Text == "8.9.1 → 8.10.0", "NET-83 a changed program is a pin on the graph: " + pin.Title + " / " + pin.Text);
        await settle(); var chart = performance.NetworkChartForVerification;
        if (chart.PinGroupsForVerification > 0) chart.ClickPinForVerification(0);
        check(chart.PinGroupsForVerification == 1 && performance.NetworkPinCardForVerification.Contains("|The curl executable was updated|8.9.1 → 8.10.0|"), "NET-83 its card says what changed: " + performance.NetworkPinCardForVerification);
        performance.CloseNetworkPopupsForVerification();

        performance.OpenNetworkEventsForVerification(); await settle(); var inbox = performance.NetworkInboxForVerification;
        await inbox.WaitRefreshForVerification().WaitAsync(ParityLimit); await settle();
        check(performance.NetworkTabForVerification == 5 && performance.NetworkTitleForVerification == "Events" && inbox.IsVisible && inbox.RowsForVerification.Length == 3, "NET-81 the bell's page lists the events: " + inbox.RowsForVerification.Length);
        CaptureNetwork("23-network-events");
        await inbox.MarkAllReadForVerification().WaitAsync(ParityLimit); await settle(); await performance.NetworkAlertCheckForVerification.WaitAsync(ParityLimit); await settle();
        check(performance.NetworkEventCountsForVerification.Unread == 0, "NET-81 Mark all read clears the bell at once: " + performance.NetworkEventCountsForVerification);

        var events = inbox.RowsForVerification.Select(r => r.Event).ToArray();
        performance.OpenNetworkEventForVerification(events.First(e => e.Kind == "ask_connect")); await settle(); bool toProtect = performance.NetworkTabForVerification == 1;
        performance.OpenNetworkEventForVerification(events.First(e => e.Kind == "device")); await settle(); bool toScanner = performance.NetworkTabForVerification == 2;
        performance.OpenNetworkEventForVerification(events.First(e => e.Kind == "app_changed")); await settle(); await performance.NetworkLoadForVerification.WaitAsync(ParityLimit); await settle();
        check(toProtect && toScanner && performance.NetworkTabForVerification == 0 && performance.NetworkTitleForVerification == "Traffic Monitor · The curl executable" && performance.NetworkChartForVerification.Points.Length is >= 40 and <= 44,
            $"NET-81 an event opens where it can be looked at: a waiting program on Protect ({toProtect}), a device on the scanner ({toScanner}), a program's graph half an hour before and until now: {performance.NetworkTitleForVerification}, {performance.NetworkChartForVerification.Points.Length} minutes");
    }

    async Task VerifyNetworkFilters247(FakeNetworkService fake, NetworkParityFake service, Action<bool, string> check, Func<Task> settle)
    {
        performance.NetworkShowColumnsForVerification(true); await settle(); await performance.NetworkLoadForVerification.WaitAsync(ParityLimit);
        performance.OpenNetworkFiltersForVerification(""); await performance.NetworkFilterLoadForVerification.WaitAsync(ParityLimit); await settle();
        string[] groups = performance.NetworkFilterGroupsForVerification;
        check(new[] { "Signature", "Publishers", "Kind of traffic", "Countries" }.All(groups.Contains) && performance.NetworkFilterRowsForVerification.Contains("Microsoft Windows"), "NET-94 the filter list: " + string.Join(", ", groups));
        CaptureNetwork("24-network-filters", performance.NetworkFilterPopupForVerification.Child as FrameworkElement);
        performance.OpenNetworkFiltersForVerification("foreign"); await performance.NetworkFilterLoadForVerification.WaitAsync(ParityLimit); await settle();
        check(performance.NetworkFilterRowsForVerification.SequenceEqual(["foreign.exe"]), "NET-94 one search box over all of them: " + string.Join(", ", performance.NetworkFilterRowsForVerification));
        performance.CloseNetworkPopupsForVerification();

        var filters = performance.NetworkFiltersForVerification; string country = NetworkGeo.Country("8.8.8.8"); string ssh = NetworkTrafficTypes.Name("tcp", 22);
        async Task Compare(string what, Action choose, Func<NetworkParityFake.Flow, bool> takes)
        {
            filters.Clear(); choose(); performance.NetworkFiltersChangedForVerification(); await settle(); await performance.NetworkLoadForVerification.WaitAsync(ParityLimit); await settle();
            long down = service.Flows.Where(takes).Sum(f => f.In), up = service.Flows.Where(takes).Sum(f => f.Out);
            var apps = performance.NetworkAppsForVerification; var hosts = performance.NetworkHostsForVerification; var points = performance.NetworkChartForVerification.Points; var ports = performance.NetworkPortsForVerification;
            check(apps.Sum(a => a.In) == down && apps.Sum(a => a.Out) == up && hosts.Sum(h => h.In) == down && hosts.Sum(h => h.Out) == up && points.Sum(p => p.In ?? 0) == down && points.Sum(p => p.Out ?? 0) == up && ports.Sum(p => p.In) == down && ports.Sum(p => p.Out) == up,
                $"NET-94 {what}: programs, hosts, kinds and graph add up to the traffic it names ({down}/{up}): programs {apps.Sum(a => a.In)}/{apps.Sum(a => a.Out)}, hosts {hosts.Sum(h => h.In)}/{hosts.Sum(h => h.Out)}, graph {points.Sum(p => p.In ?? 0)}/{points.Sum(p => p.Out ?? 0)}, kinds {ports.Sum(p => p.In)}/{ports.Sum(p => p.Out)}");
        }
        await Compare("a publisher", () => filters.Publishers.Add("Microsoft Windows"), f => f.App is 24 or 30);
        await Compare("unsigned programs", () => filters.Unsigned = true, f => f.App == 32);
        await Compare("a publisher and unsigned programs together", () => { filters.Publishers.Add("Microsoft Windows"); filters.Unsigned = true; }, _ => true);
        await Compare("a country", () => filters.Countries.Add(country), f => NetworkGeo.Country(f.Ip) == country);
        await Compare("a kind of traffic", () => filters.Types.Add(ssh), f => f.Port == "tcp/22");
        await Compare("a publisher in a country", () => { filters.Publishers.Add("Microsoft Windows"); filters.Countries.Add(country); }, f => f.App is 24 or 30 && NetworkGeo.Country(f.Ip) == country);
        check(performance.NetworkFilterChipsForVerification.Length == 3 && performance.NetworkFilterChipsForVerification[^1] == "Clear all" && performance.NetworkFilterChipsForVerification[0].StartsWith("Microsoft Windows"), "NET-94 the filters in force are chips under the toolbar: " + string.Join(" | ", performance.NetworkFilterChipsForVerification));
        CaptureNetwork("25-network-filtered");
        filters.Clear(); filters.Direction = 1; performance.NetworkFiltersChangedForVerification(); await settle(); await performance.NetworkLoadForVerification.WaitAsync(ParityLimit); await settle();
        check(performance.NetworkAppsForVerification.Sum(a => a.In) == service.Flows.Sum(f => f.In) && performance.NetworkAppsForVerification.All(a => a.Out == 0) && performance.NetworkHostsForVerification.All(h => h.Out == 0) && performance.NetworkChartForVerification.Points.All(p => p.Out is null or 0), "NET-94 download only leaves every upload out");

        filters.Clear(); filters.Types.Add(ssh); service.RefuseFilter = "This range is older than the detailed history"; performance.NetworkFiltersChangedForVerification(); await settle(); await performance.NetworkLoadForVerification.WaitAsync(ParityLimit); await settle();
        check(performance.NetworkStatusForVerification.Contains("older than the detailed history") && performance.NetworkAppsForVerification.Length == 0 && performance.NetworkHostsForVerification.Length == 0 && performance.NetworkChartForVerification.Points.Length == 0, "NET-94 a refused filter says why and leaves no unfiltered numbers: " + performance.NetworkStatusForVerification);
        service.RefuseFilter = null; filters.Clear(); performance.NetworkFiltersChangedForVerification(); await settle(); await performance.NetworkLoadForVerification.WaitAsync(ParityLimit); await settle();
        check(performance.NetworkAppsForVerification.Length == 3 && performance.NetworkFilterChipsForVerification.Length == 0, "NET-94 without filters everything is back");

        var chart = performance.NetworkChartForVerification; int slice = Array.FindIndex(chart.Points, p => p.In > 0); int asked = fake.Requests.Count;
        chart.ClickMomentForVerification(slice); await performance.NetworkMomentLoadForVerification.WaitAsync(ParityLimit); await settle();
        string[] moment = performance.NetworkMomentRowsForVerification; long from = chart.Points[slice].Start.ToUnixTimeSeconds();
        check(moment.Length == 9 && moment[0].StartsWith("All: ") && moment[1] == "# Programs" && moment[2].StartsWith("The curl executable: ") && moment[5] == "# Hosts" && fake.Requests.Skip(asked).Any(r => r.Contains("\"op\":\"usage\"") && r.Contains($"\"start\":{from},\"end\":{from + 60}")),
            "NET-94 a click on the graph lists the programs and hosts of that minute: " + string.Join(" | ", moment));
        CaptureNetwork("26-network-moment", performance.NetworkMomentPopupForVerification.Child as FrameworkElement);
        performance.NetworkShowColumnsForVerification(false);
    }

    async Task VerifyNetworkRanges247(FakeNetworkService fake, Action<bool, string> check, Func<Task> settle)
    {
        await ShowRange247("6 months", settle);
        var request = JsonNode.Parse(fake.Requests.Last(r => r.Contains("\"op\":\"usage\""))); long span = request["end"].GetValue<long>() - request["start"].GetValue<long>();
        check(span == 182L * 86400, "NET-95 6 months asks for half a year: " + span / 86400);
        await ShowRange247(PerformancePanel.AllHistory, settle);
        request = JsonNode.Parse(fake.Requests.Last(r => r.Contains("\"op\":\"usage\""))); var start = DateTimeOffset.FromUnixTimeSeconds(request["start"].GetValue<long>()).ToLocalTime();
        check(start.Year == 2026 && start.Month == 1 && start.Day == 1, "NET-95 All starts at the oldest record: " + start.ToString("yyyy-MM-dd"));

        var to = DateTimeOffset.UtcNow.AddDays(-3); to = to.AddTicks(-(to.Ticks % TimeSpan.TicksPerMinute)); var from = to.AddHours(-4);
        try
        {
            PerformancePanel.AskPeriodForVerification = (_, _) => null; performance.NetworkRangeForVerification(PerformancePanel.ChoosePeriod); await settle(); await settle();
            check(performance.NetworkRangeTextForVerification == PerformancePanel.AllHistory, "NET-95 cancelling the question keeps the range: " + performance.NetworkRangeTextForVerification);
            PerformancePanel.AskPeriodForVerification = (_, _) => (from, to); performance.NetworkRangeForVerification(PerformancePanel.ChoosePeriod); await settle(); await settle();
        }
        finally { PerformancePanel.AskPeriodForVerification = null; }
        await performance.NetworkLoadForVerification.WaitAsync(ParityLimit); await settle();
        check(performance.NetworkRangeTextForVerification == PerformancePanel.PeriodText(from, to) && fake.Requests.Any(r => r.Contains("\"op\":\"usage\"") && r.Contains($"\"start\":{from.ToUnixTimeSeconds()},\"end\":{to.ToUnixTimeSeconds()}")) && performance.NetworkChartForVerification.Points.Length == 240,
            "NET-95 a chosen period shows exactly that time: " + performance.NetworkRangeTextForVerification + ", " + performance.NetworkChartForVerification.Points.Length + " minutes");
        int before = fake.Requests.Count(r => r.Contains("\"op\":\"usage\"")); await performance.NetworkPollNowForVerification(); await settle();
        check(fake.Requests.Count(r => r.Contains("\"op\":\"usage\"")) == before, "NET-95 a chosen period is not loaded again by the clock");
        CaptureNetwork("27-network-period");
        await ShowRange247("1 hour", settle);
    }

    static void NetworkPeriodText247(Action<bool, string> check)
    {
        string Help(string key) => HelpWindow.TextForVerification(key) ?? "";
        check(Help("Network filters").Contains("Choose a period…") && Help("Network alerts").Contains("all off at first") && Help("Network recording").Contains("cannot be undone") && Help("Protect modes").Contains("files are never sent"), "NET-80 to NET-99 Help: filters, alerts, recording and Protect's modes");
        var now = new DateTimeOffset(new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Local)); var culture = System.Globalization.CultureInfo.CurrentCulture;
        string Day(int day) => new DateTime(2026, 6, day).ToString("d", culture); string At(int day, int hour) => new DateTime(2026, 6, day, hour, 0, 0).ToString("g", culture);
        var days = NetworkPeriodDialog.Read(Day(10), Day(11), now).Period;
        check(days is { } d && d.From.ToLocalTime().DateTime == new DateTime(2026, 6, 10) && d.To.ToLocalTime().DateTime == new DateTime(2026, 6, 12), "NET-95 two dates mean both whole days");
        check(NetworkPeriodDialog.Read(At(15, 11), At(16, 9), now).Period?.To == now, "NET-95 an end in the future is now");
        check(NetworkPeriodDialog.Read("nonsense", Day(11), now) is (null, { Length: > 0 }) && NetworkPeriodDialog.Read(Day(12), Day(10), now).Period == null && NetworkPeriodDialog.Read(Day(16), Day(17), now).Period == null, "NET-95 no time, a reversed period and one in the future are refused with a reason");
        var dialog = new NetworkPeriodDialog(null, "Choose a period", "Show", now.AddDays(-1), now); dialog.TypeForVerification("nonsense", Day(11));
        check(!dialog.StateForVerification.CanAccept && dialog.StateForVerification.Problem.StartsWith("“From” is not a date"), "NET-95 the button is off while a time is wrong: " + dialog.StateForVerification.Problem); dialog.Close();
    }

    async Task VerifyNetworkModes247(FakeNetworkService fake, NetworkParityFake service, Action<bool, string> check, Func<Task> settle)
    {
        performance.NetworkTabSelectForVerification(1); await settle(); await performance.ProtectLoadForVerification.WaitAsync(ParityLimit); await performance.NetworkAlertsCheckNowForVerification(); await settle();
        var asked = new List<string>(); bool answer = false; performance.NetworkModeAskForVerification = q => { asked.Add(q); return answer; };
        MenuItem Item(string header) => performance.NetworkModeMenuForVerification().Items.OfType<MenuItem>().First(i => (string)i.Header == header);
        async Task Click(MenuItem item) { item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); await performance.NetworkModeChangeForVerification.WaitAsync(ParityLimit); await settle(); }
        int Sent(string op) => fake.Requests.Count(r => r.Contains($"\"op\":\"{op}\""));
        string Button() => System.Windows.Automation.AutomationProperties.GetName(performance.NetworkModeButtonForVerification);
        try
        {
            check(Button() == "Mode: Click to block" && performance.NetworkModeMenuForVerification().Items.OfType<MenuItem>().Select(i => (string)i.Header).SequenceEqual(["Click to block", "Ask to connect", "Block all", "Save as profile…"]) && performance.NetworkAskButtonsForVerification.Length == 0, "NET-98 Click to block at first: " + Button());
            await Click(Item("Block all"));
            check(asked.SequenceEqual(["Block everything?"]) && Sent("protect_mode") == 0 && !performance.NetworkWallShownForVerification, "NET-98 Block all asks first, and Cancel changes nothing");
            answer = true; await Click(Item("Block all"));
            check(Sent("protect_mode") == 1 && performance.NetworkWallShownForVerification && performance.ProtectStatusLineForVerification == "Block all is on.", "NET-98 Block all is on, with its red mark in the heading: " + performance.ProtectStatusLineForVerification);
            CaptureNetwork("28-network-block-all");
            performance.NetworkWallEndForVerification.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); await performance.NetworkModeChangeForVerification.WaitAsync(ParityLimit); await settle();
            check(service.Mode == "click" && !performance.NetworkWallShownForVerification && asked.Count == 2, "NET-98 End ends it with one click, without a question");

            service.RefuseMode = "Switch Protect on first"; await Click(Item("Ask to connect"));
            check(performance.ProtectStatusLineForVerification.Contains("Switch Protect on first") && Button() == "Mode: Click to block", "NET-98 a refused mode says why: " + performance.ProtectStatusLineForVerification);
            service.RefuseMode = null; await Click(Item("Ask to connect")); service.Asks = [(41, "one.exe", null), (42, "two.exe", "Example Corp")];
            await performance.NetworkAlertsCheckNowForVerification(); await settle();
            check(performance.NetworkAskButtonsForVerification.Select(b => System.Windows.Automation.AutomationProperties.GetName(b)).SequenceEqual(["Keep blocked: one.exe", "Allow: one.exe", "Keep blocked: two.exe", "Allow: two.exe"]), "NET-98 the programs that wait, each with Allow and Keep blocked: " + performance.NetworkAskButtonsForVerification.Length);
            CaptureNetwork("29-network-ask");
            performance.NetworkAskButtonsForVerification[1].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); await performance.NetworkModeChangeForVerification.WaitAsync(ParityLimit); await settle();
            check(fake.Requests.Any(r => r.Contains("\"op\":\"protect_ask\"") && r.Contains("\"app\":41") && r.Contains("\"allow\":true")) && performance.NetworkAskButtonsForVerification.Length == 2 && performance.ProtectStatusLineForVerification == "one.exe: allowed.", "NET-98 Allow answers for that program: " + performance.ProtectStatusLineForVerification);
            service.Problem = "2 rules could not be read"; await performance.NetworkAlertsCheckNowForVerification(); await settle();
            check(performance.NetworkModeProblemForVerification == "2 rules could not be read" && performance.NetworkAskButtonsForVerification.Length == 2, "NET-98 the service's problem is shown, not only a tooltip");
            service.Problem = null; await Click(Item("Click to block"));
            check(performance.NetworkAskButtonsForVerification.Length == 0 && performance.ProtectStatusLineForVerification.EndsWith("The programs that waited are allowed."), "NET-98 ending Ask to connect says what happens to those that waited: " + performance.ProtectStatusLineForVerification);

            performance.NetworkProfileNameForVerification = () => "Travel_1"; await Click(Item("Save as profile…"));
            var profile = Item("Travel__1"); check(profile.IsChecked && Button() == "Mode: Click to block, profile Travel_1", "NET-98 a saved profile is in the menu: " + Button());
            await Click(profile.Items.OfType<MenuItem>().First(i => (string)i.Header == "Apply"));
            check(performance.ProtectStatusLineForVerification == "Profile Travel_1 is in force.", "NET-98 a profile is applied to the end: " + performance.ProtectStatusLineForVerification);
            service.ProfileFailures = ["C:\\Tools\\x.exe: not found"]; await Click(Item("Travel__1").Items.OfType<MenuItem>().First(i => (string)i.Header == "Apply"));
            check(performance.ProtectStatusLineForVerification.StartsWith("1 change failed: "), "NET-98 a change that failed is said: " + performance.ProtectStatusLineForVerification);
            answer = false; int asks = asked.Count; await Click(Item("Save as profile…"));
            check(asked.Count == asks + 1 && service.Profiles.Count == 1 && Sent("protect_profile") == 3, "NET-98 a name in use asks before it is replaced");

            File.Delete(Path.Combine(Settings.Dir, "network-digest.json")); performance.ResetNetworkDigestForVerification();
            await performance.NetworkDigestCheckNowForVerification(); await performance.ProtectReloadForVerification(); await settle();
            MenuItem Snooze() => performance.ProtectMenuForVerification(performance.ProtectRowsForVerification.First(r => r.Id == 32))[0];
            check(Snooze().Items.OfType<MenuItem>().Select(i => (string)i.Header).SequenceEqual(["1 hour", "3 hours", "12 hours", "1 day", "7 days", "1 month"]), "NET-99 how long notices can be snoozed");
            Snooze().Items.OfType<MenuItem>().First(i => (string)i.Header == "1 month").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); await settle();
            var held = JsonDocument.Parse(File.ReadAllText(Path.Combine(Settings.Dir, "network-digest.json"))).RootElement.GetProperty("Snoozed").EnumerateObject().Single().Value.GetInt64();
            check(Math.Abs(held - DateTimeOffset.UtcNow.AddMonths(1).ToUnixTimeSeconds()) < 60 && ((string)Snooze().Header).StartsWith("Notices snoozed until "), "NET-99 1 month is kept in the profile: " + Snooze().Header);
            Snooze().Items.OfType<MenuItem>().First(i => (string)i.Header == "End now").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); await settle();
            check((string)Snooze().Header == "Snooze notices", "NET-99 End now ends it");
        }
        finally { performance.NetworkModeAskForVerification = null; performance.NetworkProfileNameForVerification = null; }
    }

    async Task VerifyNetworkMini247(FakeNetworkService fake, Action<bool, string> check)
    {
        check(performance.NetworkMiniBesidePauseForVerification, "NET-96 the small graph window is opened on the graph beside Pause, not from the title row the other network pages share");
        var mini = NetworkMiniWindow.RegisterForVerification(); await performance.NetworkMiniPollNowForVerification().WaitAsync(ParityLimit); int asked = fake.Requests.Count;
        await performance.NetworkMiniPollNowForVerification().WaitAsync(ParityLimit);
        string[] second = fake.Requests.Skip(asked).Where(r => r.Contains("\"seconds\":10") || r.Contains("\"step\":5,") && r.Contains("\"op\":\"series\"")).ToArray();
        check(!mini.IsVisible && mini.RatesTextForVerification.Contains(MainWindow.Fmt(1000)) && mini.RatesTextForVerification.Contains(MainWindow.Fmt(500)) && second.Length >= 1 && second.All(r => r.Contains("\"op\":\"live\"")), "NET-96 the small window's figures are those of all programs, without the tunnel's own, and the past is read once: " + mini.RatesTextForVerification);
    }

    // Design review only: the three pages of Settings with the made-up service.
    async Task PictureNetworkPages247(FakeNetworkService fake, NetworkParityFake service, string pictures, Func<Task> settle)
    {
        if (string.IsNullOrEmpty(pictures)) return;
        using var client = new NetworkClient(fake.Name); foreach (var kind in NetworkEvent.Kinds) if (!kind.Always) service.Alerts.Add(kind.Id);
        var prefs = NetworkPrefs.Shared; prefs.Plan.On = true; prefs.Notify.Add("firewall"); prefs.SuspiciousList = true; service.LeftOutApps = [32];
        string keyTarget = VirusTotalKey.Target; VirusTotalKey.Target = "Pathweft/VirusTotal/Test/" + Guid.NewGuid().ToString("N");
        try
        {
        foreach (var (name, page) in new (string, FrameworkElement)[] { ("alerts", new NetworkAlertsPage(client)), ("recording", new NetworkRecordingPage(client)), ("protect", new NetworkProtectPage(client)) })
        {
            var card = new Border { Child = page, Padding = new(20), Background = Tint(), Width = 760 }; card.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Palette.E8EEF6");
            var window = new Window { Content = new ScrollViewer { Content = card }, Width = 800, Height = 700, Background = new SolidColorBrush(Color.FromRgb(20, 24, 32)) }; HiddenTrialPresentation.Prepare(window);
            try { window.Show(); await settle(); await Task.Delay(500); await settle(); CaptureNetwork("30-settings-network-" + name, card); }
            finally { window.Close(); }
        }
        }
        finally { VirusTotalKey.Target = keyTarget; }
    }
}
#endif
