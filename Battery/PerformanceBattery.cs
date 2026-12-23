// LN-23 (docs/LENOVO.md): the Performance strip's Battery card and detail view, shown on any laptop with a battery
// (no battery, no card). Polls every 2 seconds on a background thread only while on screen.
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using FileExplorer.Battery;
using FileExplorer.Thermals;

namespace FileExplorer;

internal sealed partial class PerformancePanel
{
    internal const int Battery = 7;
    readonly TextBlock batteryValue = new() { Text = "—", FontSize = 20, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(5, 0, 0, 0) };
    readonly TextBlock batterySubtitle = new() { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock batteryHeading = new() { Text = "Battery", FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    readonly PerformanceGraph batteryGraph = new() { Height = 18, Margin = new(0, 5, 0, 0), Window = PerformanceGraph.CardWindow };
    readonly Queue<(DateTimeOffset Time, double? Value)> batteryLine = new();
    readonly DispatcherTimer batteryTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly BatteryTracker batteryTracker = new();
    Button batteryCard;
    ScrollViewer batteryPage;
    StackPanel batteryBody;
    CheckBox batterySinceStart;
    BatterySnapshot batterySnapshot;
    IBatterySource batterySource = BatteryReader.Shared;

#if DEBUG
    internal bool BatteryCardShownForVerification => cards.Children.Contains(batteryCard);
    internal string BatteryCardForVerification => batteryValue.Text + " | " + batterySubtitle.Text;
    internal BatterySnapshot BatterySnapshotForVerification => batterySnapshot;
    internal StackPanel BatteryBodyForVerification => batteryBody;
    internal void SetBatterySourceForVerification(IBatterySource source) { batterySource = source ?? BatteryReader.Shared; batterySnapshot = null; }
    internal Task BatteryPollForVerification() => PollBatteryAsync();
#endif

    void BuildBattery()
    {
        var header = new Grid { MinHeight = 27 };
        header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        header.ColumnDefinitions.Add(new());
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        batteryHeading.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        batterySubtitle.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        header.Children.Add(batteryHeading);
        Grid.SetColumn(batteryValue, 1);
        header.Children.Add(batteryValue);
        var body = new StackPanel();
        body.Children.Add(header);
        body.Children.Add(batterySubtitle);
        body.Children.Add(batteryGraph);
        batteryCard = new Button
        {
            Content = body,
            Padding = new Thickness(12, 9, 14, 9),
            Margin = new Thickness(10, 0, 0, 0),
            Focusable = true,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        batteryCard.SetResourceReference(StyleProperty, "PerformanceCard");
        AutomationProperties.SetName(batteryCard, "Battery details");
        batteryCard.Click += (_, _) => Select(Battery);
        batteryTimer.Tick += (_, _) => _ = PollBatteryAsync();
        IsVisibleChanged += (_, _) => { if (Showing) { batteryTimer.Start(); _ = PollBatteryAsync(); } else batteryTimer.Stop(); };
        SizeChanged += (_, _) =>
        {
            bool compact = ActualWidth < 900, tight = ActualWidth < 600;
            var head = (Grid)batteryValue.Parent; head.MinHeight = compact ? 42 : 27;
            Grid.SetRow(batteryValue, compact ? 1 : 0); Grid.SetColumn(batteryValue, compact ? 0 : 1); Grid.SetColumnSpan(batteryValue, compact ? 2 : 1);
            batteryValue.FontSize = tight ? 11 : compact ? 16 : 20; batteryValue.Margin = new Thickness(compact ? 0 : 5, 0, 0, 0);
            batterySubtitle.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            batteryCard.Padding = tight ? new Thickness(6, 9, 6, 9) : new Thickness(12, 9, 14, 9);
            batteryCard.Margin = new Thickness(tight ? 4 : 10, 0, 0, 0);
        };
    }

    async Task PollBatteryAsync()
    {
        if (disposed || !Showing) return;
        bool sinceStart = ThermalsSettings.Read().BatterySinceStart;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var snap = await batteryTracker.TryReadAsync(batterySource, sinceStart, TimeSpan.FromSeconds(2), cancel.Token);
        if (disposed || snap == null) return;
        batterySnapshot = snap;
        bool hasBattery = snap.Batteries.Length > 0;
        if (hasBattery && !cards.Children.Contains(batteryCard)) { cards.Children.Add(batteryCard); cards.Columns = cards.Children.Count; }
        else if (!hasBattery && cards.Children.Contains(batteryCard)) { cards.Children.Remove(batteryCard); cards.Columns = cards.Children.Count; if (selected == Battery) Select(-1); }
        if (!hasBattery) return;

        var first = snap.Batteries[0];
        batteryValue.Text = first.Percent is int pct ? pct + "%" : "—";
        batterySubtitle.Text = BatterySummary(first);
        batteryCard.ToolTip = "Battery · " + batteryValue.Text + " · " + batterySubtitle.Text;
        var now = DateTimeOffset.UtcNow;
        while (batteryLine.Count > 0 && now - batteryLine.Peek().Time > PerformanceGraph.CardWindow) batteryLine.Dequeue();
        batteryLine.Enqueue((now, first.Percent));
        batteryGraph.Set(batteryLine.ToArray(), 100);
        if (selected == Battery) RenderBatteryPage();
    }

    void ShowBattery()
    {
        if (batteryPage == null)
        {
            batteryBody = new StackPanel();
            batterySinceStart = new CheckBox
            {
                Content = "Count on battery since the last start only",
                IsChecked = ThermalsSettings.Read().BatterySinceStart,
                Margin = new Thickness(0, 0, 0, 10),
            };
            AutomationProperties.SetName(batterySinceStart, "Count on battery since the last start only");
            batterySinceStart.Click += (_, _) =>
            {
                ThermalsSettings.Set(ThermalsSettings.BatterySinceStartKey, batterySinceStart.IsChecked == true);
                _ = PollBatteryAsync();
            };
            var root = new StackPanel();
            root.Children.Add(new TextBlock { Text = "Battery", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
            root.Children.Add(batterySinceStart);
            root.Children.Add(batteryBody);
            batteryPage = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
        details.Child = batteryPage;
        RenderBatteryPage();
    }

    void RenderBatteryPage()
    {
        if (batteryBody == null || batterySnapshot == null) return;
        batteryBody.Children.Clear();
        bool multiple = batterySnapshot.Batteries.Length > 1;
        for (int i = 0; i < batterySnapshot.Batteries.Length; i++)
        {
            var b = batterySnapshot.Batteries[i];
            if (multiple)
                batteryBody.Children.Add(new TextBlock { Text = $"Battery {i + 1}", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, i > 0 ? 10 : 0, 0, 4) });
            if (b.Percent is int pct) AddBatteryRow("Charge", pct + "%");
            AddBatteryRow("State", BatteryStateText(b));
            if (b.IsLowBattery) AddBatteryRow("Warning", "Low battery");
            if (b.TimeLeftSec is int sec) AddBatteryRow("Time left", FormatDuration(TimeSpan.FromSeconds(sec)));
            if (!b.RelativeUnits && b.RateMw is int rate)
            {
                string dir = rate > 0 ? "Charging rate" : rate < 0 ? "Discharging rate" : "Rate";
                AddBatteryRow(dir, FormatWatts(rate));
                if (b.MinRateMw is int min) AddBatteryRow("Lowest rate", FormatWatts(min));
                if (b.MaxRateMw is int max) AddBatteryRow("Highest rate", FormatWatts(max));
            }
            if (b.TemperatureC is double temp) AddBatteryRow("Temperature", FormattableString.Invariant($"{temp:0.0} °C"));
            if (!b.RelativeUnits && b.RemainingMwh is int rem) AddBatteryRow("Present capacity", FormatWh(rem));
            if (!b.RelativeUnits && b.FullChargeMwh is int full) AddBatteryRow("Full charge capacity", FormatWh(full));
            if (!b.RelativeUnits && b.DesignMwh is int design) AddBatteryRow("Design capacity", FormatWh(design));
            if (b.HealthPercent is double health) AddBatteryRow("Health", FormattableString.Invariant($"{health:0.0}%"));
            if (b.CycleCount is int cycles) AddBatteryRow("Cycle count", cycles.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(b.Manufactured)) AddBatteryRow("Manufactured", b.Manufactured);
            if (!string.IsNullOrEmpty(b.FirstUsed)) AddBatteryRow("First used", b.FirstUsed);
        }
        if (batterySnapshot.OnBatterySince is DateTime since)
        {
            var elapsed = DateTime.Now - since;
            string text = elapsed >= TimeSpan.Zero ? $"{since:g} ({FormatDuration(elapsed)})" : since.ToString("g", CultureInfo.CurrentCulture);
            AddBatteryRow("On battery since", text);
        }
    }

    void AddBatteryRow(string label, string value)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 3) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(180) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis };
        l.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(v, 1);
        row.Children.Add(l);
        row.Children.Add(v);
        batteryBody.Children.Add(row);
    }

    static string BatterySummary(BatterySample b)
    {
        if (b.IsLowBattery) return "Low battery";
        if (!b.RelativeUnits && b.RateMw is int rate and not 0) return (rate > 0 ? "Charging " : "Discharging ") + FormatWatts(rate);
        return BatteryStateText(b);
    }

    static string BatteryStateText(BatterySample b) =>
        b.IsCharging ? "Charging" : b.IsDischarging ? "On battery" : b.IsOnLine ? "Plugged in" : "On battery";

    static string FormatWatts(int mw) => FormattableString.Invariant($"{mw / 1000.0:+0.00;-0.00;0.00} W");
    static string FormatWh(int mwh) => FormattableString.Invariant($"{mwh / 1000.0:0.00} Wh");
    static string FormatDuration(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{Math.Max(1, (int)Math.Round(t.TotalMinutes))} min";
}
