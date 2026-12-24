using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer;

// NET-81, NET-96 to NET-98: beside the Network view's title: the data plan, Block all's red mark, the bell and the small
// graph window; under it, once after an absence, "While you were away". Each is there only while it is used.
internal sealed partial class PerformancePanel
{
    readonly StackPanel networkTools = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel networkPlanBox = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0), Visibility = Visibility.Collapsed, Background = Brushes.Transparent };
    readonly Grid networkPlanBar = new() { Width = 72, Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
    readonly TextBlock networkPlanText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel networkWallBox = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0), Visibility = Visibility.Collapsed };
    readonly StackPanel networkAway = new() { Visibility = Visibility.Collapsed };
    readonly TextBlock networkAwayText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock networkBellCount = new() { FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    Button networkBell, networkMiniButton, networkAwayEvents;
    Task networkAwayLoad = Task.CompletedTask;

    void BuildNetworkHeading(Grid heading)
    {
        heading.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        heading.RowDefinitions.Add(new() { Height = GridLength.Auto }); heading.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Button Icon(string glyph, string name, Action click, UIElement beside = null)
        {
            var button = Action(glyph, click); button.MinWidth = 30; button.MinHeight = 28; button.Padding = new(8, 0, 8, 0); button.Margin = new(4, 0, 0, 0);
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock { Text = glyph, FontFamily = new("Segoe Fluent Icons"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            if (beside != null) content.Children.Add(beside);
            button.Content = content; button.ToolTip = name; AutomationProperties.SetName(button, name); return button;
        }
        networkPlanBox.Children.Add(networkPlanBar); networkPlanBox.Children.Add(networkPlanText); networkTools.Children.Add(networkPlanBox);
        var wall = PerformanceDetailBar.Chip("Everything is blocked", "RiskHigh"); wall.Margin = new(0, 0, 6, 0);
        var end = Action("End", () => ChangeNetworkMode(networkModes?.Before ?? "click")); end.MinHeight = 28; end.Padding = new(10, 0, 10, 0); end.Margin = new(0); AutomationProperties.SetName(end, "End Block all"); end.ToolTip = "End Block all";
        networkWallBox.Children.Add(wall); networkWallBox.Children.Add(end); networkTools.Children.Add(networkWallBox);
        networkBell = Icon("\uEA8F", "Events", () => OpenNetworkTab(5), networkBellCount); networkBell.Visibility = Visibility.Collapsed; networkTools.Children.Add(networkBell);
        networkMiniButton = Icon("\uEE49", "Small graph window on top", ToggleNetworkMini); networkTools.Children.Add(networkMiniButton);
        Grid.SetColumn(networkTools, 1); heading.Children.Add(networkTools);

        var card = new Border { CornerRadius = new(6), BorderThickness = new(1), Padding = new(12, 5, 6, 5), Margin = new(0, 8, 0, 0) };
        card.SetResourceReference(Border.BackgroundProperty, "AccentSoft"); card.SetResourceReference(Border.BorderBrushProperty, "AccentEdge");
        var line = new DockPanel(); card.Child = line; networkAway.Children.Add(card);
        var close = Icon("\uE711", "Close", () => networkAway.Visibility = Visibility.Collapsed); DockPanel.SetDock(close, Dock.Right); line.Children.Add(close);
        networkAwayEvents = Action("Show events", () => { networkAway.Visibility = Visibility.Collapsed; OpenNetworkTab(5); }); networkAwayEvents.MinHeight = 28; networkAwayEvents.Margin = new(8, 0, 0, 0);
        DockPanel.SetDock(networkAwayEvents, Dock.Right); line.Children.Add(networkAwayEvents); line.Children.Add(networkAwayText);
        Grid.SetRow(networkAway, 1); Grid.SetColumnSpan(networkAway, 2); heading.Children.Add(networkAway);
        ShowNetworkHeading();
    }

    void ShowNetworkHeading()
    {
        if (networkBell == null) return;
        bool alerts = networkOptions?.Alerts.Count > 0;
        networkBell.Visibility = alerts || networkEventsTotal > 0 ? Visibility.Visible : Visibility.Collapsed;
        networkBellCount.Text = networkUnread > 999 ? "999+" : networkUnread.ToString("N0", CultureInfo.CurrentCulture);
        networkBellCount.Visibility = networkUnread > 0 ? Visibility.Visible : Visibility.Collapsed;
        networkBellCount.SetResourceReference(TextBlock.ForegroundProperty, networkUnreadWarnings > 0 ? "RiskCaution" : "Accent");
        string bell = networkUnread == 0 ? "Events: none unread" : $"Events: {networkUnread:N0} unread" + (networkUnreadWarnings > 0 ? $", {networkUnreadWarnings:N0} warning{(networkUnreadWarnings == 1 ? "" : "s")}" : "");
        networkBell.ToolTip = bell; AutomationProperties.SetName(networkBell, bell);
        networkWallBox.Visibility = networkModes?.Mode == "block_all" ? Visibility.Visible : Visibility.Collapsed;
        networkMiniButton.Tag = NetworkMiniWindow.Current != null ? "on" : null; AutomationProperties.SetItemStatus(networkMiniButton, NetworkMiniWindow.Current != null ? "On" : "Off");

        var plan = NetworkPrefs.Shared.Plan;
        networkPlanBox.Visibility = plan.On && networkPlanState != null ? Visibility.Visible : Visibility.Collapsed;
        if (!plan.On || networkPlanState is not { } state) return;
        string tone = state.Percent >= 100 ? "RiskHigh" : state.Percent >= 75 ? "RiskCaution" : "Accent";
        networkPlanBar.Children.Clear(); networkPlanBar.ColumnDefinitions.Clear();
        double share = Math.Clamp(state.Percent / 100, 0, 1);
        networkPlanBar.ColumnDefinitions.Add(new() { Width = new GridLength(share, GridUnitType.Star) }); networkPlanBar.ColumnDefinitions.Add(new() { Width = new GridLength(1 - share, GridUnitType.Star) });
        var back = new Border { CornerRadius = new(3) }; back.SetResourceReference(Border.BackgroundProperty, "Palette.12FFFFFF"); Grid.SetColumnSpan(back, 2); networkPlanBar.Children.Add(back);
        var used = new Border { CornerRadius = new(3) }; used.SetResourceReference(Border.BackgroundProperty, tone); networkPlanBar.Children.Add(used);
        string days = state.DaysLeft == 1 ? "1 day left" : $"{state.DaysLeft:N0} days left";
        networkPlanText.Text = $"{PlanGb(state.Used)} of {PlanGb(state.LimitBytes)} · {days}";
        string counted = "Counts " + string.Join(", ", new[] { plan.CountUpload ? "downloads and uploads" : "downloads only", plan.CountLan ? "the local network" : null, plan.CountTailscale ? "Tailscale" : null }.Where(x => x != null));
        string tip = $"Data plan since {state.From.ToString("d", CultureInfo.CurrentCulture)}, {state.Percent:0} %\n{counted}"
            + (state.Expected is { } expected ? $"\nAt this rate {PlanGb(expected)} by {state.Next.ToString("d", CultureInfo.CurrentCulture)}" : "")
            + (LeftOutText() is { } left ? $"\nNot recorded and not counted: {left}" : "");
        networkPlanBox.ToolTip = tip; AutomationProperties.SetName(networkPlanBox, networkPlanText.Text + "\n" + tip);
    }

    // NET-97: once per return after an hour or more. Called with each poll of the view.
    void LookAtNetwork()
    {
        var prefs = NetworkPrefs.Shared;
        if (!prefs.WhileAway || selected != Network || !Showing) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), last = prefs.LastLook;
        if (last > 0 && now - last < 60 && now >= last) return;
        prefs.LastLook = now; prefs.Save(false);
        if (last > 0 && now - last >= 3600) networkAwayLoad = ShowNetworkAwayAsync(last, now, networkAlertsStop.Token);
    }

    async Task ShowNetworkAwayAsync(long from, long to, CancellationToken token)
    {
        try
        {
            if (await AlertsReader.RequestAsync("usage", new { start = from, end = to }, token) is not { } usage) return;
            var since = DateTimeOffset.FromUnixTimeSeconds(from);
            var apps = NetworkAppRow.ParseUsage(usage).Where(r => r.Kind != "tunnel" && r.In + r.Out > 0).OrderByDescending(r => r.In + r.Out).ToArray();
            int fresh = (await NetworkIdentitiesAsync(token)).Count(i => i.Kind != "tunnel" && i.FirstSeen >= since);
            int events = 0;
            try { if (await AlertsReader.RequestAsync("events", new { limit = 200 }, token) is { } answer) events = NetworkEvent.Parse(answer).Count(e => e.Last >= since); }
            catch (InvalidOperationException) { } // an older service
            if (token.IsCancellationRequested || apps.Length == 0 && fresh == 0 && events == 0) return;
            var parts = new List<string>();
            if (fresh > 0) parts.Add(fresh == 1 ? "1 new program" : $"{fresh:N0} new programs");
            if (events > 0) parts.Add(events == 1 ? "1 event" : events >= 200 ? "200 or more events" : $"{events:N0} events");
            if (apps.Length > 0) parts.Add($"↓ {MainWindow.Fmt(apps.Sum(a => a.In))} ↑ {MainWindow.Fmt(apps.Sum(a => a.Out))}, most by {apps[0].Name ?? "an unknown program"} ({MainWindow.Fmt(apps[0].In + apps[0].Out)})");
            networkAwayText.Text = $"While you were away ({NetworkEvent.Span(to - from)}): {string.Join(" · ", parts)}"; networkAwayText.ToolTip = networkAwayText.Text;
            networkAwayEvents.Visibility = events > 0 ? Visibility.Visible : Visibility.Collapsed;
            networkAway.Visibility = Visibility.Visible;
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or JsonException) { }
    }

#if DEBUG
    internal Button NetworkBellForVerification => networkBell;
    internal (bool Shown, string Text, string Tip) NetworkPlanBoxForVerification => (networkPlanBox.Visibility == Visibility.Visible, networkPlanText.Text, networkPlanBox.ToolTip as string);
    internal bool NetworkWallShownForVerification => networkWallBox.Visibility == Visibility.Visible;
    internal string NetworkAwayForVerification => networkAway.Visibility == Visibility.Visible ? networkAwayText.Text : null;
    internal Task NetworkAwayLoadForVerification => networkAwayLoad;
    internal void LookAtNetworkForVerification() => LookAtNetwork();
#endif
}
