using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer.Thermals;

// THERM-10: one spike row in the Thermals page's table (taskbar-thermals' spike log columns).
public sealed class ThermalsSpikeRow
{
    public string Time { get; init; }
    public string Reason { get; init; }
    public string Before { get; init; }
    public string Cpu { get; init; }
    public string CpuLoad { get; init; }
    public string Gpu { get; init; }
    public string GpuLoad { get; init; }
    public string Top { get; init; }
}

// THERM-08: one stability event in the Thermals page's list; New marks events after the last Mark as seen.
public sealed class ThermalsStabilityRow
{
    public string Time { get; init; }
    public string Title { get; init; }
    public string Severity { get; init; }
    public string New { get; init; }
}

// THERM-06, THERM-10: the CPU and GPU series of one measure (temperature, power or usage) over the shared time windows,
// in the Traffic Monitor's graph style (NET-54): soft overlaid areas, CPU in Accent and GPU in TransferWarn, the scale at
// the top left, a dashed hover line with the slice's time and both values at the top centre, the time axis below.
internal sealed class ThermalsChart : FrameworkElement
{
    const double Head = 26, Axis = 18;
    float[] cpu = [], gpu = [];
    long from, to;
    string unit = "°C";
    double low, high;
    int? hover;
    internal int CpuPoints { get; private set; }
    internal int GpuPoints { get; private set; }
    internal (double Low, double High) Scale => (low, high);

    internal ThermalsChart() { Focusable = false; ClipToBounds = true; Cursor = Cursors.Cross; }

    /// Buckets both series into at most 600 slots over the range; a slot without readings is a gap.
    internal void Set(HardwareSeries cpuSeries, HardwareSeries gpuSeries, DateTimeOffset start, DateTimeOffset end, string valueUnit)
    {
        from = start.ToUnixTimeMilliseconds(); to = Math.Max(from + 1, end.ToUnixTimeMilliseconds()); unit = valueUnit;
        int step = Math.Max(cpuSeries?.Step ?? 1, gpuSeries?.Step ?? 1);
        int count = (int)Math.Clamp((to - from) / (step * 1000L), 1, 600);
        cpu = Bucket(cpuSeries, count); gpu = Bucket(gpuSeries, count);
        CpuPoints = cpuSeries?.Points.Length ?? 0; GpuPoints = gpuSeries?.Points.Length ?? 0;
        var values = cpu.Concat(gpu).Where(v => !float.IsNaN(v)).ToArray();
        if (values.Length == 0) { low = 0; high = 0; }
        else if (unit == "°C")
        {
            low = Math.Max(0, Math.Floor((values.Min() - 5) / 10) * 10);
            high = Math.Max(low + 10, Math.Ceiling((values.Max() + 5) / 10) * 10);
        }
        else if (unit == "%") { low = 0; high = 100; }
        else { low = 0; high = Math.Max(1, Math.Ceiling(values.Max() * 1.08)); }
        hover = null; InvalidateVisual();
    }

    float[] Bucket(HardwareSeries series, int count)
    {
        var sum = new double[count]; var n = new int[count];
        if (series != null)
            foreach (var (t, avg, _) in series.Points)
            {
                if (avg is not { } v || t < from || t > to) continue;
                int slot = (int)Math.Clamp((t - from) * count / (to - from), 0, count - 1);
                sum[slot] += v; n[slot]++;
            }
        var result = new float[count];
        for (int i = 0; i < count; i++) result[i] = n[i] > 0 ? (float)(sum[i] / n[i]) : float.NaN;
        return result;
    }

    Rect Plot => new(0, Head, Math.Max(0, ActualWidth), Math.Max(0, ActualHeight - Head - Axis));
    Brush Find(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;
    string Value(float v) => float.IsNaN(v) ? "--" + unit : v.ToString(unit == "W" ? "0" : "0", CultureInfo.CurrentCulture) + unit;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int count = cpu.Length;
        if (count == 0) return;
        int slot = (int)Math.Clamp(e.GetPosition(this).X / Math.Max(1, Plot.Width) * count, 0, count - 1);
        if (slot != hover) { hover = slot; InvalidateVisual(); }
    }
    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); hover = null; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (ActualWidth < 120 || ActualHeight < 80) return;
        var plot = Plot; int count = cpu.Length;
        var muted = Find("Muted", Brushes.Gray); var ink = Find("Palette.E8EEF6", Brushes.White);
        var cpuBrush = Find("Accent", Brushes.SteelBlue); var gpuBrush = Find("TransferWarn", Brushes.Orange);
        var grid = new Pen(NetworkChart.Tint(muted, 0x2A), 1);
        dc.DrawLine(grid, new(0, plot.Top), new(plot.Right, plot.Top)); dc.DrawLine(grid, new(0, plot.Bottom), new(plot.Right, plot.Bottom));
        double TimeX(DateTimeOffset t) => (t.ToUnixTimeMilliseconds() - from) * plot.Width / Math.Max(1, to - from);
        var start = DateTimeOffset.FromUnixTimeMilliseconds(from); var end = DateTimeOffset.FromUnixTimeMilliseconds(to);
        if (count == 0 || high <= low)
        {
            const string empty = "No readings in this range";
            NetworkChart.DrawText(this, dc, empty, new(Math.Max(0, plot.Width / 2 - NetworkChart.MeasureText(this, empty, 11) / 2), plot.Top + plot.Height / 2 - 8), muted);
            if (to > from) NetworkChart.Ticks(this, dc, start, end, TimeX, plot.Width, plot.Bottom, muted);
            return;
        }
        double step = plot.Width / count;
        double Y(double v) => plot.Bottom - Math.Clamp((v - low) / (high - low), 0, 1) * plot.Height;
        dc.PushClip(new RectangleGeometry(plot));
        // The middle grid line, then the GPU behind the CPU.
        dc.DrawLine(grid, new(0, Y((low + high) / 2)), new(plot.Right, Y((low + high) / 2)));
        if (gpu.Any(v => !float.IsNaN(v))) dc.DrawGeometry(NetworkChart.Tint(gpuBrush, 0x70), null, NetworkChart.Curve(gpu, k => (k + 0.5) * step, step, Y, plot.Bottom));
        if (cpu.Any(v => !float.IsNaN(v))) dc.DrawGeometry(NetworkChart.Tint(cpuBrush, 0x8C), null, NetworkChart.Curve(cpu, k => (k + 0.5) * step, step, Y, plot.Bottom));
        dc.Pop();
        string Scale(double v) => v.ToString("0", CultureInfo.CurrentCulture) + unit;
        NetworkChart.DrawText(this, dc, Scale(high), new(0, 5), muted, 11);
        if (low > 0) NetworkChart.DrawText(this, dc, Scale(low), new(2, plot.Bottom - 16), muted, 10);
        if (hover is { } h && h < count)
        {
            var at = DateTimeOffset.FromUnixTimeMilliseconds(from + (to - from) * h / count).ToLocalTime();
            string when = at.ToString(to - from > 86_400_000 ? "ddd HH:mm" : (to - from) / count < 60_000 ? "HH:mm:ss" : "HH:mm", CultureInfo.CurrentCulture);
            (string Text, Brush Brush)[] parts = [("CPU " + Value(cpu[h]), cpuBrush), ("GPU " + Value(gpu[h]), gpuBrush)];
            double ww = NetworkChart.MeasureText(this, when, 11) + 14; var widths = parts.Select(p => NetworkChart.MeasureText(this, p.Text, 12) + 12).ToArray();
            double x0 = Math.Max(0, plot.Width / 2 - (ww + widths.Sum()) / 2);
            NetworkChart.DrawText(this, dc, when, new(x0, 5), ink, 11); x0 += ww;
            for (int i = 0; i < parts.Length; i++) { NetworkChart.DrawText(this, dc, parts[i].Text, new(x0, 4), parts[i].Brush, 12); x0 += widths[i]; }
            double hx = (h + 0.5) * step;
            dc.DrawLine(new Pen(NetworkChart.Tint(ink, 0x90), 1) { DashStyle = DashStyles.Dash }, new(hx, plot.Top), new(hx, plot.Bottom));
        }
        NetworkChart.Ticks(this, dc, start, end, TimeX, plot.Width, plot.Bottom, muted);
    }
}

/// THERM-06, THERM-10: the Thermals view, shared by the Performance strip's Thermals page (page: true, with the spike table
/// and the stability events) and the helper's panel opened from the taskbar readout (page: false). It reads everything from
/// the hardware service (HardwareClient) once a second while shown.
internal sealed class ThermalsView : Grid
{
    static readonly (string Label, string Glyph, string Unit, string Cpu, string Gpu)[] Measures =
    [
        ("Temperature", "", "°C", "cpu_temp", "gpu_temp"),
        ("Power", "", "W", "cpu_power", "gpu_power"),
        ("Usage", "", "%", "cpu_load", "gpu_load"),
    ];
    readonly bool page;
    readonly ComboBox range = new() { MinWidth = 120, Margin = new(0, 0, 8, 6), VerticalAlignment = VerticalAlignment.Center };
    readonly Button[] measureButtons;
    readonly WrapPanel chips = new() { Margin = new(0, 2, 0, 6) };
    readonly ThermalsChart chart = new() { MinHeight = 160 };
    readonly ListView spikes = new() { BorderThickness = new(0), Background = Brushes.Transparent };
    readonly ListView stability = new() { BorderThickness = new(0), Background = Brushes.Transparent };
    readonly Button markSeen = new() { Content = "Mark as seen", Margin = new(0, 0, 0, 4), HorizontalAlignment = HorizontalAlignment.Right };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly StabilityWatcher stabilityWatcher;
    readonly Func<CoolerSnapshot> cooler;
    int measure, tab;
    readonly DockPanel bar = new() { LastChildFill = false };
    TextBlock spikesHeading;
    DockPanel stabilityHead;
    bool busy, historyStale = true;
    internal static string TemperatureGlyph => Measures[0].Glyph;
    long lastHistory, lastSpikes;
    bool spikesDue = true;
    HardwareSnapshot snapshot;
    /// Raised after each snapshot read (null when the service did not answer).
    internal event Action<HardwareSnapshot> Snapshot;

    internal ThermalsView(bool page, StabilityWatcher stability = null, Func<CoolerSnapshot> cooler = null)
    {
        this.page = page; stabilityWatcher = stability; this.cooler = cooler;
        foreach (var height in page
            ? new[] { GridLength.Auto, GridLength.Auto, new GridLength(3, GridUnitType.Star), GridLength.Auto, new GridLength(2, GridUnitType.Star), GridLength.Auto, new GridLength(1, GridUnitType.Star) }
            : new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            RowDefinitions.Add(new() { Height = height });

        // Row 0: the range picker and the measure pill (Temperature, Power, Usage).
        range.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(range, "Thermals range"); range.ToolTip = "Thermals time range";
        TimeWindows.Fill(range, HardwareClient.HistoryKept);
        range.SelectionChanged += (_, _) => { historyStale = true; _ = RefreshAsync(); };
        bar.Children.Add(range);
        measureButtons = Measures.Select((m, i) =>
        {
            var b = PerformancePanel.NetworkSegment(new Button(), m.Glyph, m.Label, "Show " + m.Label.ToLowerInvariant());
            b.Click += (_, _) => SelectMeasure(i);
            return b;
        }).ToArray();
        var pill = PerformancePanel.NetworkPill(measureButtons); pill.Margin = new(0, 0, 0, 6);
        bar.Children.Add(pill);
        Children.Add(bar);
        // Row 1: the value chips.
        AutomationProperties.SetName(chips, "Thermals values"); SetRow(chips, 1); Children.Add(chips);
        // Row 2: the graph.
        AutomationProperties.SetName(chart, "Thermals graph"); SetRow(chart, 2); Children.Add(chart);
        if (page)
        {
            spikesHeading = Heading("Temperature spikes"); SetRow(spikesHeading, 3);
            Table(spikes, "Temperature spikes", [("Time", "Time", 140), ("Reason", "Reason", 130), ("CPU °C before", "Before", 100), ("CPU °C", "Cpu", 70), ("CPU %", "CpuLoad", 64), ("GPU °C", "Gpu", 70), ("GPU %", "GpuLoad", 64), ("Top CPU processes", "Top", 360)]);
            SetRow(spikes, 4); Children.Add(spikes);
            var head = new DockPanel { Margin = new(0, 8, 0, 0) };
            markSeen.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(markSeen, "Mark stability events as seen");
            markSeen.ToolTip = "Events after this moment belong to the current settings";
            markSeen.Click += (_, _) => MarkSeen();
            DockPanel.SetDock(markSeen, Dock.Right); head.Children.Add(markSeen);
            head.Children.Add(Label("Stability events"));
            SetRow(head, 5); Children.Add(head); stabilityHead = head;
            Table(this.stability, "Stability events", [("Time", "Time", 140), ("Event", "Title", 280), ("Severity", "Severity", 110), ("", "New", 60)]);
            SetRow(this.stability, 6); Children.Add(this.stability);
        }
        SelectMeasure(0);
        timer.Tick += (_, _) => _ = RefreshAsync();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { historyStale = true; spikesDue = true; timer.Start(); _ = RefreshAsync(); }
            else timer.Stop();
        };
    }

    /// THERM-19: the page's internal tabs; 0 shows the temperatures (graph and spikes), 1 the stability events.
    internal void ShowTab(int index)
    {
        if (!page) return;
        tab = index;
        bool temps = index == 0;
        foreach (UIElement e in new UIElement[] { bar, chips, chart, spikesHeading, spikes }) e.Visibility = temps ? Visibility.Visible : Visibility.Collapsed;
        foreach (UIElement e in new UIElement[] { stabilityHead, stability }) e.Visibility = temps ? Visibility.Collapsed : Visibility.Visible;
        var heights = temps
            ? new[] { GridLength.Auto, GridLength.Auto, new GridLength(3, GridUnitType.Star), GridLength.Auto, new GridLength(2, GridUnitType.Star), new GridLength(0), new GridLength(0) }
            : new[] { new GridLength(0), new GridLength(0), new GridLength(0), new GridLength(0), new GridLength(0), GridLength.Auto, new GridLength(1, GridUnitType.Star) };
        for (int i = 0; i < heights.Length; i++) RowDefinitions[i].Height = heights[i];
        spikesDue = true; _ = RefreshAsync();
    }

    /// Stability events after the last Mark as seen (for the tab's label).
    internal int NewStabilityEvents
    {
        get
        {
            if (stabilityWatcher == null) return 0;
            var ack = ThermalsSettings.Read().StabilityAck;
            return stabilityWatcher.Since(null).Count(e => ack == null || e.Time > ack);
        }
    }

    TextBlock Label(string text)
    {
        var t = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        return t;
    }
    TextBlock Heading(string text)
    {
        var t = Label(text); t.Margin = new(0, 8, 0, 4); Children.Add(t);
        return t;
    }

    static void Table(ListView list, string name, (string Header, string Property, double Width)[] columns)
    {
        list.SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6"); AutomationProperties.SetName(list, name);
        VirtualizingPanel.SetIsVirtualizing(list, true); ScrollViewer.SetCanContentScroll(list, true);
        var view = new GridView { AllowsColumnReorder = false };
        foreach (var (header, property, width) in columns)
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding(property)); text.SetBinding(ToolTipProperty, new Binding(property));
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis); text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            view.Columns.Add(new GridViewColumn { Header = header, CellTemplate = new DataTemplate { VisualTree = text }, Width = width });
        }
        list.View = view;
    }

    void SelectMeasure(int index)
    {
        measure = index;
        for (int i = 0; i < measureButtons.Length; i++) measureButtons[i].Tag = i == index ? "on" : null;
        historyStale = true; _ = RefreshAsync();
    }

    internal async Task RefreshAsync()
    {
        if (busy || !IsVisible && !Verifying) return;
        busy = true;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            HardwareSnapshot now;
            try { now = await HardwareClient.SnapshotAsync(cancel.Token); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { now = null; }
            snapshot = now; ShowChips(now); Snapshot?.Invoke(now);
            var span = TimeWindows.Span(range);
            long every = span <= TimeSpan.FromHours(1) ? 2_000 : span <= TimeSpan.FromDays(1) ? 30_000 : 300_000;
            if (now != null && (historyStale || Environment.TickCount64 - lastHistory >= every))
            {
                historyStale = false; lastHistory = Environment.TickCount64;
                var m = Measures[measure]; var to = DateTimeOffset.UtcNow; var from = to - span;
                try
                {
                    var cpu = HardwareClient.HistoryAsync(m.Cpu, from, to, cancel.Token);
                    var gpu = HardwareClient.HistoryAsync(m.Gpu, from, to, cancel.Token);
                    chart.Set(await cpu, await gpu, from, to, m.Unit);
                }
                catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { historyStale = true; }
            }
            if (page && now != null && (spikesDue || Environment.TickCount64 - lastSpikes >= 10_000))
            {
                spikesDue = false; lastSpikes = Environment.TickCount64;
                try { ShowSpikes(await HardwareClient.SpikesAsync(200, cancel.Token) ?? []); }
                catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { spikesDue = true; }
                ShowStability();
            }
        }
        finally { busy = false; }
    }

    void ShowChips(HardwareSnapshot now)
    {
        chips.Children.Clear();
        void Add(string text, string tone, string tip = null) { var chip = PerformanceDetailBar.Chip(text, tone); if (tip != null) chip.ToolTip = tip; chips.Children.Add(chip); }
        if (now == null) { Add("Hardware service not running", "RiskHigh", HardwareClient.Shared.LastError); return; }
        var r = now.Reading; var settings = ThermalsSettings.Read();
        string Tone(double? t, int hot, string normal) => t is { } v && v >= hot ? "RiskHigh" : normal;
        string V(double? v, string format, string suffix) => v is { } x ? x.ToString(format, CultureInfo.CurrentCulture) + suffix : null;
        if (now.Stale) Add("Reading is stale", "RiskHigh", "The hardware service's last sample is older than 3 seconds");
        Add("CPU " + ThermalsMetrics.Temp(r.CpuTemp), Tone(r.CpuTemp, settings.CpuHot, "Accent"), r.CpuTemp == null ? "CPU temperature needs the PawnIO driver" : null);
        if (V(r.CpuLoad, "0", "%") is { } load) Add("CPU " + load, "Accent");
        if (V(r.CpuPower, "0", " W") is { } power) Add("CPU " + power, "Accent");
        if (V(r.CpuClock / 1000, "0.00", " GHz") is { } clock) Add("CPU " + clock, "Accent", "Fastest core");
        if (V(r.SocVoltage, "0.000", " V") is { } soc) Add("SoC " + soc, "Muted");
        if (V(r.CoreVoltage, "0.000", " V") is { } core) Add("Core " + core, "Muted");
        Add("GPU " + ThermalsMetrics.Temp(r.GpuTemp), Tone(r.GpuTemp, settings.GpuHot, "TransferWarn"));
        if (V(r.GpuHotspot, "0", "°C") is { } hotspot) Add("Hotspot " + hotspot, "TransferWarn");
        if (V(r.GpuMemTemp, "0", "°C") is { } memTemp) Add("GPU memory " + memTemp, "TransferWarn");
        if (V(r.GpuLoad, "0", "%") is { } gpuLoad) Add("GPU " + gpuLoad, "TransferWarn");
        if (V(r.GpuPower, "0", " W") is { } gpuPower) Add("GPU " + gpuPower, "TransferWarn");
        if (V(r.GpuMemClock, "N0", " MHz") is { } memClock) Add("GPU memory " + memClock, "TransferWarn");
        foreach (var fan in r.Fans) if (fan.Rpm is { } rpm) Add($"{fan.Name} {rpm.ToString("N0", CultureInfo.CurrentCulture)} RPM", "Muted");
        if (cooler?.Invoke() is { State: CoolerState.Connected } c) Add($"{c.Name} {c.Detail}", "Muted", c.FromPathweft ? "From Pathweft's cooler control" : "From THRM");
        string since = now.MaxSince is { } s ? "Since " + s.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : null;
        if (now.MaxCpu is { } maxCpu) Add("Max CPU " + ThermalsMetrics.Temp(maxCpu), Tone(maxCpu, settings.CpuHot, "Accent"), since);
        if (now.MaxGpu is { } maxGpu) Add("Max GPU " + ThermalsMetrics.Temp(maxGpu), Tone(maxGpu, settings.GpuHot, "TransferWarn"), since);
    }

    static string Number(double? v, string suffix = "") => v is { } x ? x.ToString("0", CultureInfo.CurrentCulture) + suffix : "";

    void ShowSpikes(HardwareSpike[] rows) => spikes.ItemsSource = rows.Select(s => new ThermalsSpikeRow
    {
        Time = s.Time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
        Reason = s.ReasonText, Before = Number(s.Before), Cpu = Number(s.Temp), CpuLoad = Number(s.CpuLoad),
        Gpu = Number(s.GpuTemp), GpuLoad = Number(s.GpuLoad), Top = s.TopText,
    }).ToArray();

    void ShowStability()
    {
        if (stabilityWatcher == null) return;
        var ack = ThermalsSettings.Read().StabilityAck;
        var events = stabilityWatcher.Since(null);
        stability.ItemsSource = events.Select(e => new ThermalsStabilityRow
        {
            Time = e.Time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), Title = e.Title,
            Severity = e.Serious ? "Serious" : "Listed only", New = ack == null || e.Time > ack ? "New" : "",
        }).ToArray();
        markSeen.IsEnabled = events.Any(e => ack == null || e.Time > ack);
    }

    void MarkSeen()
    {
        ThermalsSettings.SetTime("stabilityack", DateTimeOffset.Now);
        ShowStability();
    }

    internal HardwareSnapshot Current => snapshot;

#if DEBUG
    internal static bool Verifying;
    internal string[] ChipsForVerification => chips.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text).ToArray();
    internal string[] ChipTonesForVerification => chips.Children.OfType<Border>().Select(b => (string)b.Tag).ToArray();
    internal (int Cpu, int Gpu, double Low, double High) SeriesForVerification => (chart.CpuPoints, chart.GpuPoints, chart.Scale.Low, chart.Scale.High);
    internal ThermalsSpikeRow[] SpikesForVerification => spikes.ItemsSource as ThermalsSpikeRow[] ?? [];
    internal ThermalsStabilityRow[] StabilityForVerification => stability.ItemsSource as ThermalsStabilityRow[] ?? [];
    internal void MeasureForVerification(int index) => SelectMeasure(index);
    internal void MarkSeenForVerification() => MarkSeen();
    internal int TabForVerification => tab;
    internal bool ChartShownForVerification => chart.Visibility == Visibility.Visible;
    internal bool StabilityShownForVerification => stability.Visibility == Visibility.Visible;
    internal async Task RefreshForVerificationAsync() { historyStale = true; spikesDue = true; await RefreshAsync(); }
#else
    const bool Verifying = false;
#endif
}
