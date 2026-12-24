using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// NET-95: the Traffic Monitor's ranges: the shared windows, All (from the oldest record) and a period of the owner's choice.
internal sealed partial class PerformancePanel
{
    internal const string AllHistory = "All", ChoosePeriod = "Choose a period…";
    (DateTimeOffset From, DateTimeOffset To)? networkPeriod;
    string networkRangeBefore, networkPeriodLabel;
    bool networkRangeFilling;
    DateTimeOffset? networkEarliest;
    DateTimeOffset networkEarliestAt;

    bool NetworkAllShown => networkRange.SelectedItem as string == AllHistory;
    // A chosen period stands still: it is never live and the clock does not reload it.
    bool NetworkFixed => networkPeriod != null && networkRange.SelectedItem as string == networkPeriodLabel;
    TimeSpan NetworkSpan => NetworkFixed ? networkPeriod.Value.To - networkPeriod.Value.From : NetworkAllShown ? TimeSpan.FromDays(365) : TimeWindows.Span(networkRange);
    // MONITOR-46: 5 minutes is the live view; up to 15 minutes the graph reads 5-second buckets and reloads every 5 seconds.
    bool NetworkLive => !NetworkFixed && NetworkSpan <= TimeSpan.FromMinutes(5);
    bool NetworkFine => NetworkSpan <= TimeSpan.FromMinutes(15);

    void FillNetworkRanges(string choose)
    {
        networkRangeFilling = true;
        try
        {
            var labels = TimeWindows.UpTo(TimeSpan.FromDays(365)).Append(AllHistory);
            if (networkPeriodLabel != null) labels = labels.Append(networkPeriodLabel);
            string[] all = labels.Append(ChoosePeriod).ToArray();
            networkRange.ItemsSource = all;
            int index = Array.IndexOf(all, choose);
            networkRange.SelectedIndex = index >= 0 ? index : Array.IndexOf(all, TimeWindows.All.First(w => w.Span == TimeWindows.Default).Label);
            networkRangeBefore = networkRange.SelectedItem as string;
        }
        finally { networkRangeFilling = false; }
    }

    void NetworkRangeChosen()
    {
        if (networkRangeFilling || networkRange.SelectedItem is not string label) return;
        if (label == ChoosePeriod)
        {
            // The picker shows the range that is in force while the question is open.
            FillNetworkRanges(networkRangeBefore);
            Dispatcher.BeginInvoke(() =>
            {
                if (disposed) return;
                var (from, to) = NetworkWindow();
                if (AskNetworkPeriod(from, to) is { } period) ShowNetworkPeriod(period.From, period.To);
            });
            return;
        }
        networkRangeBefore = label;
        networkApp = null; networkAppName = null; networkAppKind = null; networkZoom = null;
        LoadNetwork();
    }

    // Shows exactly this period, optionally of one app.
    internal void ShowNetworkPeriod(DateTimeOffset from, DateTimeOffset to, long? app = null, string appName = null, string appKind = null)
    {
        var now = DateTimeOffset.UtcNow;
        if (to > now) to = now;
        if (to - from < TimeSpan.FromMinutes(1)) from = to.AddMinutes(-1);
        networkPeriod = (from, to); networkPeriodLabel = PeriodText(from, to);
        FillNetworkRanges(networkPeriodLabel);
        networkApp = app; networkAppName = app == null ? null : appName; networkAppKind = app == null ? null : appKind; networkZoom = null;
        LoadNetwork();
    }

    internal static string PeriodText(DateTimeOffset from, DateTimeOffset to)
    {
        DateTime a = from.ToLocalTime().DateTime, b = to.ToLocalTime().DateTime;
        var culture = CultureInfo.CurrentCulture;
        if (a.TimeOfDay == TimeSpan.Zero && b.TimeOfDay == TimeSpan.Zero && b > a)
            return b == a.AddDays(1) ? a.ToString("d", culture) : $"{a.ToString("d", culture)} – {b.AddDays(-1).ToString("d", culture)}";
        return $"{a.ToString("g", culture)} – {(a.Date == b.Date ? b.ToString("t", culture) : b.ToString("g", culture))}";
    }

    (DateTimeOffset Start, DateTimeOffset End) NetworkWindow()
    {
        if (NetworkFixed) return networkPeriod.Value;
        var end = DateTimeOffset.UtcNow;
        if (!NetworkAllShown) return (end - NetworkSpan, end);
        var start = networkEarliest ?? end.AddDays(-365);
        return (start < end.AddHours(-1) ? start : end.AddHours(-1), end);
    }

    // All starts at the oldest record; the service says where each level of detail begins.
    async Task ReadNetworkEarliestAsync(CancellationToken token)
    {
        if (!NetworkAllShown || networkEarliest != null && DateTimeOffset.UtcNow - networkEarliestAt < TimeSpan.FromMinutes(10)) return;
        if (await networkClient.RequestAsync("health", null, token) is not { } answer) return;
        networkEarliest = Earliest(answer); networkEarliestAt = DateTimeOffset.UtcNow;
    }
    internal static DateTimeOffset? Earliest(JsonElement health)
    {
        if (!health.TryGetProperty("store", out var store) || !store.TryGetProperty("tiers", out var tiers)) return null;
        DateTimeOffset? From(string tier) => tiers.TryGetProperty(tier, out var t) && NetworkEvent.Text(t, "from") is { } text ? NetworkChart.Key(text, tier) : null;
        DateTimeOffset? first = null;
        foreach (var tier in new[] { "fine", "minute", "hour", "day" }) if (From(tier) is { } at && (first == null || at < first)) first = at;
        // A month says less than the day it began on, when that day is still known.
        if (From("month") is not { } month) return first;
        return first is { } f && month.ToLocalTime() is var m && f.ToLocalTime() is var l && m.Year == l.Year && m.Month == l.Month ? f : first == null || month < first ? month : first;
    }

    // The graph's rows with the unit they are in. The service answers a filtered graph from its per-second rows, summed to
    // minutes up to 6 hours and to hours beyond; hours of more than two weeks are shown as days, as without a filter.
    async Task<(JsonElement? Answer, string Tier)> NetworkSeriesAsync(DateTimeOffset start, DateTimeOffset end, object filter, CancellationToken token)
    {
        long f = start.ToUnixTimeSeconds(), t = end.ToUnixTimeSeconds();
        if (NetworkFine)
        {
            var fine = await networkClient.RequestAsync("series", new { start = f, end = t, step = 5, app = networkApp, filter }, token);
            // An old period no longer has its seconds; its minutes or hours are still there.
            if (fine is not { } answer || !NetworkFixed || !answer.TryGetProperty("covered", out var covered) || covered.ValueKind != JsonValueKind.False) return (fine, "fine");
        }
        var series = await networkClient.RequestAsync("series", new { start = f, end = t, app = networkApp, filter }, token);
        string tier = series is { } s ? NetworkEvent.Text(s, "tier") ?? "minute" : "minute";
        if (tier == "fine") tier = t - f <= 6 * 3600 ? "minute" : t - f <= 14 * 86400 ? "hour" : "day";
        return (series, tier);
    }

    // The two times, in the PC's own date format. Null: cancelled.
    (DateTimeOffset From, DateTimeOffset To)? AskNetworkPeriod(DateTimeOffset from, DateTimeOffset to)
    {
#if DEBUG
        if (AskPeriodForVerification != null) return AskPeriodForVerification(from, to);
#endif
        return NetworkPeriodDialog.Ask(Window.GetWindow(this), "Choose a period", "Show", from, to);
    }
#if DEBUG
    internal static Func<DateTimeOffset, DateTimeOffset, (DateTimeOffset, DateTimeOffset)?> AskPeriodForVerification;
#endif
}

// Two times as text, checked while they are typed. Also asks for the period that is cleared (NET-92).
internal sealed class NetworkPeriodDialog : Window
{
    readonly TextBox first, last;
    readonly TextBlock problem = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0), MinHeight = 16 };
    readonly Button accept;
    (DateTimeOffset From, DateTimeOffset To)? period;

    internal static (DateTimeOffset From, DateTimeOffset To)? Ask(Window owner, string title, string ok, DateTimeOffset from, DateTimeOffset to)
    {
        var dialog = new NetworkPeriodDialog(owner, title, ok, from, to);
#if DEBUG
        HiddenTrialPresentation.Prepare(dialog);
#endif
        return dialog.ShowDialog() == true ? dialog.period : null;
    }

    internal NetworkPeriodDialog(Window owner, string title, string ok, DateTimeOffset from, DateTimeOffset to)
    {
        Title = title; Width = 380; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Background = Brushes.Transparent;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen; Owner = owner;
        FontFamily = new("Segoe UI Variable Text, Segoe UI"); FontSize = 12; SetResourceReference(ForegroundProperty, "Palette.E8EEF6");
        first = Box("From", from); last = Box("To", to);
        var panel = new StackPanel(); panel.SetResourceReference(MarginProperty, "AuxiliaryMargin");
        panel.Children.Add(new TextBlock { Text = title, FontSize = 14, Margin = new(0, 0, 0, 12) });
        panel.Children.Add(Row("From", first)); panel.Children.Add(Row("To", last));
        problem.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); panel.Children.Add(problem);
        accept = new() { Content = ok, IsDefault = true, Tag = "on", Margin = new(6, 0, 0, 0) }; accept.SetResourceReference(StyleProperty, "AuxiliaryAction");
        accept.Click += (_, _) => { if (period != null) DialogResult = true; };
        var cancel = new Button { Content = "Cancel", IsCancel = true }; cancel.SetResourceReference(StyleProperty, "AuxiliaryAction");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 14, 0, 0) };
        buttons.Children.Add(cancel); buttons.Children.Add(accept); panel.Children.Add(buttons);
        var root = new Grid { Background = MainWindow.Tint() }; root.Children.Add(panel); Content = root;
        AuxiliaryWindows.Prepare(this, root);
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);
        Loaded += (_, _) =>
        {
#if DEBUG
            if (!HiddenTrialPresentation.SuppressFocus(this))
#endif
            { first.Focus(); first.SelectAll(); }
        };
        Check();
    }

    TextBox Box(string name, DateTimeOffset time)
    {
        var box = new TextBox { Text = time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) }.Styled();
        AutomationProperties.SetName(box, name); box.TextChanged += (_, _) => Check();
        return box;
    }
    static DockPanel Row(string label, TextBox box)
    {
        var row = new DockPanel { Margin = new(0, 0, 0, 8) };
        var text = new TextBlock { Text = label, Width = 60, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(text); row.Children.Add(box); return row;
    }

    void Check()
    {
        if (accept == null) return;
        var (value, text) = Read(first.Text, last.Text, DateTimeOffset.Now);
        period = value; accept.IsEnabled = value != null; problem.Text = text;
    }

    // A date without a time means the whole day: from its start, or to its end.
    internal static ((DateTimeOffset From, DateTimeOffset To)? Period, string Text) Read(string from, string to, DateTimeOffset now)
    {
        string example = now.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);
        if (Time(from, false) is not { } a) return (null, "“From” is not a date and time, such as " + example);
        if (Time(to, true) is not { } b) return (null, "“To” is not a date and time, such as " + example);
        if (a >= now) return (null, "“From” lies in the future");
        if (b > now) b = now;
        if (b <= a) return (null, "“To” must be later than “From”");
        if (b - a < TimeSpan.FromMinutes(1)) return (null, "The period must be at least a minute");
        return ((a, b), PerformancePanel.PeriodText(a, b));
    }
    static DateTimeOffset? Time(string text, bool end)
    {
        if (!DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out var time) || time.Year < 1990 || time.Year > 9000) return null;
        // Only a date, or only a time (which means today)?
        bool dateOnly = time.TimeOfDay == TimeSpan.Zero && !text.Contains(CultureInfo.CurrentCulture.DateTimeFormat.TimeSeparator);
        if (dateOnly && end) time = time.AddDays(1);
        return new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Local));
    }

#if DEBUG
    internal (string Problem, bool CanAccept) StateForVerification => (problem.Text, accept.IsEnabled);
    internal void TypeForVerification(string from, string to) { first.Text = from; last.Text = to; }
#endif
}
