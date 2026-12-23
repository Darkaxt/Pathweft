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

// THERM-06, THERM-10: the series of one measure (temperature, power, usage or fan speed) over the shared time windows,
// in the Traffic Monitor's graph style (NET-54): soft overlaid areas, the scale at the top left, a dashed hover line with
// the slice's time and the values at the top centre, the time axis below. THERM-33 (ported from THRM, 655646e,
// HistoryCharts.tsx, history-utils.tsx, lib/temperature-history.ts): the cooler events as dashed vertical lines, recording
// gaps shaded, drag-to-zoom (double-click resets) and each series' peak and average over the shown span.
internal sealed class ThermalsChart : FrameworkElement
{
    internal sealed record Series(string Label, string BrushKey, HardwareSeries Data);
    const double Head = 26, Axis = 18;
    // THRM TIMELINE_MARKER_CAP, HISTORY_GAP_FACTOR and HISTORY_GAP_FLOOR_MS.
    internal const int MarkerCap = 12;
    const int GapFactor = 3;
    const long GapFloorMs = 30_000;
    Series[] series = [];
    float[][] values = [];
    HardwareEvent[] events = [], markers = [];
    (long Start, long End)[] gaps = [];
    long rangeFrom, rangeTo, from, to;
    long? zoomFrom, zoomTo;
    string unit = "°C";
    double low, high;
    int? hover;
    double? dragStart, dragNow;
    internal int CpuPoints => series.Length > 0 ? series[0].Data?.Points.Length ?? 0 : 0;
    internal int GpuPoints => series.Length > 1 ? series[1].Data?.Points.Length ?? 0 : 0;
    internal (double Low, double High) Scale => (low, high);
    internal bool Zoomed => zoomFrom != null;
    /// The range the series were read for (the zoom lies inside it).
    internal (long From, long To) Range => (rangeFrom, rangeTo);
    /// Raised when a drag zooms in or the zoom is reset.
    internal event Action ZoomChanged;

    internal ThermalsChart() { Focusable = false; ClipToBounds = true; Cursor = Cursors.Cross; }

    /// Buckets every series into at most 600 slots over the shown span (the zoom inside the range, or the range); a slot
    /// without readings is a gap.
    internal void Set(Series[] next, HardwareEvent[] timeline, DateTimeOffset start, DateTimeOffset end, string valueUnit)
    {
        series = next; events = timeline ?? []; unit = valueUnit;
        rangeFrom = start.ToUnixTimeMilliseconds(); rangeTo = Math.Max(rangeFrom + 1, end.ToUnixTimeMilliseconds());
        Layout();
    }

    /// Returns to the chosen range (Reset zoom, a double-click or another range).
    internal void ResetZoom()
    {
        if (zoomFrom == null) return;
        zoomFrom = zoomTo = null;
        Layout();
        ZoomChanged?.Invoke();
    }

    internal void ZoomTo(long start, long end)
    {
        start = Math.Max(start, rangeFrom); end = Math.Min(end, rangeTo);
        if (end - start < 1000) return;
        zoomFrom = start; zoomTo = end;
        Layout();
        ZoomChanged?.Invoke();
    }

    void Layout()
    {
        from = zoomFrom ?? rangeFrom; to = Math.Max(from + 1, zoomTo ?? rangeTo);
        int step = Math.Max(1, series.Select(s => s.Data?.Step ?? 1).DefaultIfEmpty(1).Max());
        int count = (int)Math.Clamp((to - from) / (step * 1000L), 1, 600);
        values = series.Select(s => Bucket(s.Data, count)).ToArray();
        var all = values.SelectMany(v => v).Where(v => !float.IsNaN(v)).ToArray();
        if (all.Length == 0) { low = 0; high = 0; }
        else if (unit == "°C")
        {
            low = Math.Max(0, Math.Floor((all.Min() - 5) / 10) * 10);
            high = Math.Max(low + 10, Math.Ceiling((all.Max() + 5) / 10) * 10);
        }
        else if (unit == "%") { low = 0; high = 100; }
        else { low = 0; high = Math.Max(1, Math.Ceiling(all.Max() * 1.08)); }
        gaps = Gaps(step * 1000L);
        markers = Markers(events.Where(e => e.T >= from && e.T <= to));
        hover = null; InvalidateVisual();
    }

    float[] Bucket(HardwareSeries data, int count)
    {
        var sum = new double[count]; var n = new int[count];
        if (data != null)
            foreach (var (t, avg, _) in data.Points)
            {
                if (avg is not { } v || t < from || t > to) continue;
                int slot = (int)Math.Clamp((t - from) * count / (to - from), 0, count - 1);
                sum[slot] += v; n[slot]++;
            }
        var result = new float[count];
        for (int i = 0; i < count; i++) result[i] = n[i] > 0 ? (float)(sum[i] / n[i]) : float.NaN;
        return result;
    }

    /// THRM historyGapThresholdMs and findHistoryGaps: a stretch between readings longer than three times their median
    /// spacing (at least the sample interval), and at least 30 s, is a recording gap.
    (long, long)[] Gaps(long sampleMs)
    {
        var times = series.SelectMany(s => s.Data?.Points ?? []).Where(p => p.Avg != null).Select(p => p.T).Distinct().Order().ToArray();
        if (times.Length < 2) return [];
        var deltas = times.Zip(times.Skip(1), (a, b) => b - a).Where(d => d > 0).Order().ToArray();
        long median = deltas.Length == 0 ? 0 : deltas.Length % 2 == 1 ? deltas[deltas.Length / 2] : (deltas[deltas.Length / 2 - 1] + deltas[deltas.Length / 2]) / 2;
        long threshold = Math.Max(Math.Max(median, sampleMs) * GapFactor, GapFloorMs);
        var found = new List<(long, long)>();
        for (int i = 1; i < times.Length; i++)
            if (times[i] - times[i - 1] > threshold && times[i] >= from && times[i - 1] <= to) found.Add((times[i - 1], times[i]));
        return found.ToArray();
    }

    /// THRM's marker choice: at most 12, by priority (disconnect, then sleep and resume, then curve, then mode), newest first
    /// within a kind; shown oldest first.
    internal static HardwareEvent[] Markers(IEnumerable<HardwareEvent> shown) =>
        shown.OrderByDescending(e => e.Priority).ThenByDescending(e => e.T).Take(MarkerCap).OrderBy(e => e.T).ToArray();

    /// The peak and average of each series over the shown span, counting only readings above zero (THRM summarizeHistoryPoints);
    /// null when it has none.
    internal (string Label, string BrushKey, double? Peak, double? Average)[] Summary() => series.Select(s =>
    {
        var shown = (s.Data?.Points ?? []).Where(p => p.T >= from && p.T <= to).ToArray();
        var averages = shown.Where(p => p.Avg > 0).Select(p => p.Avg.Value).ToArray();
        var peaks = shown.Select(p => p.Max ?? p.Avg).Where(v => v > 0).Select(v => v.Value).ToArray();
        return (s.Label, s.BrushKey, peaks.Length > 0 ? peaks.Max() : (double?)null, averages.Length > 0 ? averages.Average() : (double?)null);
    }).ToArray();

    Rect Plot => new(0, Head, Math.Max(0, ActualWidth), Math.Max(0, ActualHeight - Head - Axis));
    Brush Find(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;
    internal string Value(double v) => double.IsNaN(v) ? "--" + Suffix : v.ToString(unit == "RPM" ? "N0" : "0", CultureInfo.CurrentCulture) + Suffix;
    string Suffix => unit is "°C" or "%" ? unit : " " + unit;
    double X(long t) => (t - from) * Plot.Width / Math.Max(1, to - from);
    long TimeAt(double x) => from + (long)(Math.Clamp(x / Math.Max(1, Plot.Width), 0, 1) * (to - from));

    /// The marker within 4 pixels of x, or the recording gap under it (named on hover).
    internal string HoverNote(double x)
    {
        // Every marker within 4 pixels, oldest first, so markers at the same moment are all named (issue 104).
        var near = markers.Where(m => Math.Abs(X(m.T) - x) <= 4).OrderBy(m => m.T).ToArray();
        if (near.Length > 0)
            return string.Join(" · ", near.Select(m => m.Label + " " + DateTimeOffset.FromUnixTimeMilliseconds(m.T).ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture)));
        long t = TimeAt(x);
        return gaps.Any(g => t > g.Start && t < g.End) ? "Recording gap" : null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2) { dragStart = dragNow = null; ResetZoom(); e.Handled = true; return; }
        if (values.Length == 0 || values[0].Length == 0) return;
        dragStart = dragNow = e.GetPosition(this).X;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (dragStart is not { } a) return;
        double b = e.GetPosition(this).X;
        dragStart = dragNow = null;
        ReleaseMouseCapture();
        // THRM's selection: a drag of a few pixels is a click, not a zoom.
        if (Math.Abs(b - a) >= 6) ZoomTo(TimeAt(Math.Min(a, b)), TimeAt(Math.Max(a, b)));
        else InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int count = values.Length > 0 ? values[0].Length : 0;
        if (count == 0) return;
        double x = e.GetPosition(this).X;
        if (dragStart != null) { dragNow = x; InvalidateVisual(); }
        int slot = (int)Math.Clamp(x / Math.Max(1, Plot.Width) * count, 0, count - 1);
        if (slot != hover || dragStart != null) { hover = slot; hoverX = x; InvalidateVisual(); }
        else if (Math.Abs(hoverX - x) >= 1) { hoverX = x; InvalidateVisual(); }
    }
    double hoverX;
    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); hover = null; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (ActualWidth < 120 || ActualHeight < 80) return;
        var plot = Plot; int count = values.Length > 0 ? values[0].Length : 0;
        var muted = Find("Muted", Brushes.Gray); var ink = Find("Palette.E8EEF6", Brushes.White);
        var brushes = series.Select(s => Find(s.BrushKey, Brushes.SteelBlue)).ToArray();
        var grid = new Pen(NetworkChart.Tint(muted, 0x2A), 1);
        dc.DrawLine(grid, new(0, plot.Top), new(plot.Right, plot.Top)); dc.DrawLine(grid, new(0, plot.Bottom), new(plot.Right, plot.Bottom));
        double TimeX(DateTimeOffset t) => X(t.ToUnixTimeMilliseconds());
        var start = DateTimeOffset.FromUnixTimeMilliseconds(from); var end = DateTimeOffset.FromUnixTimeMilliseconds(to);
        dc.PushClip(new RectangleGeometry(plot));
        // Recording gaps behind everything (THRM ReferenceArea).
        var gapFill = NetworkChart.Tint(muted, 0x22);
        foreach (var (gs, ge) in gaps) dc.DrawRectangle(gapFill, null, new Rect(new Point(Math.Max(0, X(gs)), plot.Top), new Point(Math.Min(plot.Right, X(ge)), plot.Bottom)));
        dc.Pop();
        if (count == 0 || high <= low)
        {
            const string empty = "No readings in this range";
            NetworkChart.DrawText(this, dc, empty, new(Math.Max(0, plot.Width / 2 - NetworkChart.MeasureText(this, empty, 11) / 2), plot.Top + plot.Height / 2 - 8), muted);
            DrawMarkers(dc, plot, ink, muted);
            // A span without readings still names the markers and gaps under the pointer (issue 104).
            if (hover != null && HoverNote(hoverX) is { } emptyNote)
                NetworkChart.DrawText(this, dc, emptyNote, new(Math.Max(0, plot.Width / 2 - NetworkChart.MeasureText(this, emptyNote, 12) / 2), 4), ink, 12);
            if (to > from) NetworkChart.Ticks(this, dc, start, end, TimeX, plot.Width, plot.Bottom, muted);
            return;
        }
        double step = plot.Width / count;
        double Y(double v) => plot.Bottom - Math.Clamp((v - low) / (high - low), 0, 1) * plot.Height;
        dc.PushClip(new RectangleGeometry(plot));
        // The middle grid line, then the series from the last to the first, so the first is in front.
        dc.DrawLine(grid, new(0, Y((low + high) / 2)), new(plot.Right, Y((low + high) / 2)));
        for (int i = values.Length - 1; i >= 0; i--)
            if (values[i].Any(v => !float.IsNaN(v)))
                dc.DrawGeometry(NetworkChart.Tint(brushes[i], i == 0 ? (byte)0x8C : (byte)0x70), null, NetworkChart.Curve(values[i], k => (k + 0.5) * step, step, Y, plot.Bottom));
        dc.Pop();
        DrawMarkers(dc, plot, ink, muted);
        if (dragStart is { } a && dragNow is { } b)
            dc.DrawRectangle(NetworkChart.Tint(ink, 0x24), new Pen(NetworkChart.Tint(ink, 0x60), 1), new Rect(new Point(Math.Min(a, b), plot.Top), new Point(Math.Max(a, b), plot.Bottom)));
        string Scale(double v) => v.ToString(unit == "RPM" ? "N0" : "0", CultureInfo.CurrentCulture) + Suffix;
        NetworkChart.DrawText(this, dc, Scale(high), new(0, 5), muted, 11);
        if (low > 0) NetworkChart.DrawText(this, dc, Scale(low), new(2, plot.Bottom - 16), muted, 10);
        if (hover is { } h && h < count)
        {
            var at = DateTimeOffset.FromUnixTimeMilliseconds(from + (to - from) * h / count).ToLocalTime();
            string when = at.ToString(to - from > 86_400_000 ? "ddd HH:mm" : (to - from) / count < 60_000 ? "HH:mm:ss" : "HH:mm", CultureInfo.CurrentCulture);
            var parts = series.Select((s, i) => (Text: s.Label + " " + Value(values[i][h]), Brush: brushes[i])).ToList();
            if (HoverNote(hoverX) is { } note) parts.Add((note, ink));
            double ww = NetworkChart.MeasureText(this, when, 11) + 14; var widths = parts.Select(p => NetworkChart.MeasureText(this, p.Text, 12) + 12).ToArray();
            double x0 = Math.Max(0, plot.Width / 2 - (ww + widths.Sum()) / 2);
            NetworkChart.DrawText(this, dc, when, new(x0, 5), ink, 11); x0 += ww;
            for (int i = 0; i < parts.Count; i++) { NetworkChart.DrawText(this, dc, parts[i].Text, new(x0, 4), parts[i].Brush, 12); x0 += widths[i]; }
            double hx = (h + 0.5) * step;
            dc.DrawLine(new Pen(NetworkChart.Tint(ink, 0x90), 1) { DashStyle = DashStyles.Dash }, new(hx, plot.Top), new(hx, plot.Bottom));
        }
        NetworkChart.Ticks(this, dc, start, end, TimeX, plot.Width, plot.Bottom, muted);
    }

    /// THRM's markers: disconnect red, sleep and resume muted, the others in the text colour; dashed.
    void DrawMarkers(DrawingContext dc, Rect plot, Brush ink, Brush muted)
    {
        var error = Find("TransferError", Brushes.IndianRed);
        foreach (var m in markers)
        {
            var brush = m.Kind == "disconnect" ? error : m.Kind == "resume" ? muted : ink;
            double x = X(m.T);
            dc.DrawLine(new Pen(NetworkChart.Tint(brush, 0xC0), 1.2) { DashStyle = new DashStyle([3, 3], 0) }, new(x, plot.Top), new(x, plot.Bottom));
        }
    }

#if DEBUG
    internal (string Kind, string Key, long T)[] MarkersForVerification => markers.Select(m => (m.Kind, m.Key, m.T)).ToArray();
    internal (long Start, long End)[] GapsForVerification => gaps;
    internal (long From, long To) ShownForVerification => (from, to);
    internal string[] SeriesForVerification => series.Select(s => s.Label + "|" + s.BrushKey + "|" + (s.Data?.Points.Length ?? 0)).ToArray();
#endif
}

/// THERM-06, THERM-10: the Thermals view, shared by the Performance strip's Thermals page (page: true, with the spike table
/// and the stability events) and the helper's panel opened from the taskbar readout (page: false). It reads everything from
/// the hardware service (HardwareClient) once a second while shown.
internal sealed class ThermalsView : Grid
{
    static readonly (string Label, string Glyph, string Unit, (string Label, string Metric, string Brush)[] Series)[] Measures =
    [
        ("Temperature", "", "°C", [("CPU", "cpu_temp", "Accent"), ("GPU", "gpu_temp", "TransferWarn")]),
        ("Power", "", "W", [("CPU", "cpu_power", "Accent"), ("GPU", "gpu_power", "TransferWarn")]),
        ("Usage", "", "%", [("CPU", "cpu_load", "Accent"), ("GPU", "gpu_load", "TransferWarn")]),
        // THERM-33 (THRM's fan chart): the cooler in THRM's green, the laptop's fans as CPU and GPU.
        ("Fans", "", "RPM", [("Cooler", "cooler_rpm", "NetworkAllowed"), ("CPU fan", "cpu_fan_rpm", "Accent"), ("GPU fan", "gpu_fan_rpm", "TransferWarn")]),
    ];
    readonly bool page;
    readonly ComboBox range = new() { MinWidth = 120, Margin = new(0, 0, 8, 6), VerticalAlignment = VerticalAlignment.Center };
    readonly Button[] measureButtons;
    readonly WrapPanel chips = new() { Margin = new(0, 2, 0, 6) };
    readonly ThermalsChart chart = new() { MinHeight = 160 };
    // THERM-33: the graph with each series' peak and average below it, and Reset zoom beside the measures.
    readonly DockPanel graph = new();
    readonly WrapPanel summary = new() { Margin = new(0, 4, 0, 0) };
    readonly Button resetZoom = new() { Content = "Reset zoom", Margin = new(8, 0, 0, 6), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    readonly ListView spikes = new() { BorderThickness = new(0), Background = Brushes.Transparent };
    readonly ListView stability = new() { BorderThickness = new(0), Background = Brushes.Transparent };
    readonly Button markSeen = new() { Content = "Mark as seen", Margin = new(0, 0, 0, 4), HorizontalAlignment = HorizontalAlignment.Right };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly StabilityWatcher stabilityWatcher;
    readonly Func<CoolerSnapshot> cooler;
    int measure, tab;
    readonly DockPanel bar = new() { LastChildFill = false };
    TextBlock spikesHeading, stabilityStatus;
    DockPanel stabilityHead;
    bool busy, historyStale = true;
    (long From, long To)? pinned;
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
        range.SelectionChanged += (_, _) => { chart.ResetZoom(); historyStale = true; _ = RefreshAsync(); };
        bar.Children.Add(range);
        measureButtons = Measures.Select((m, i) =>
        {
            var b = PerformancePanel.NetworkSegment(new Button(), m.Glyph, m.Label, "Show " + m.Label.ToLowerInvariant());
            b.Click += (_, _) => SelectMeasure(i);
            return b;
        }).ToArray();
        var pill = PerformancePanel.NetworkPill(measureButtons); pill.Margin = new(0, 0, 0, 6);
        bar.Children.Add(pill);
        resetZoom.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(resetZoom, "Reset zoom");
        resetZoom.ToolTip = "Show the whole range again (or double-click the graph)";
        resetZoom.Click += (_, _) => chart.ResetZoom();
        bar.Children.Add(resetZoom);
        chart.ZoomChanged += () =>
        {
            resetZoom.Visibility = chart.Zoomed ? Visibility.Visible : Visibility.Collapsed; ShowSummary();
            // Issue 106: while zoomed the range is held where the zoom was made, so the rolling refresh never drops the
            // zoom's start; the reset reads the current range again.
            pinned = chart.Zoomed ? chart.Range : null;
            if (!chart.Zoomed) { historyStale = true; _ = RefreshAsync(); }
        };
        Children.Add(bar);
        // Row 1: the value chips.
        AutomationProperties.SetName(chips, "Thermals values"); SetRow(chips, 1); Children.Add(chips);
        // Row 2: the graph, with the peak and average of each series below it.
        AutomationProperties.SetName(chart, "Thermals graph"); chart.ToolTip = "Drag on the chart to select a time range";
        AutomationProperties.SetName(summary, "Thermals peaks and averages");
        DockPanel.SetDock(summary, Dock.Bottom); graph.Children.Add(summary); graph.Children.Add(chart);
        SetRow(graph, 2); Children.Add(graph);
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
            var stTitles = new StackPanel();
            stTitles.Children.Add(Label("Stability events"));
            stabilityStatus = new TextBlock { FontSize = 11, Visibility = Visibility.Collapsed };
            stabilityStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            stTitles.Children.Add(stabilityStatus);
            head.Children.Add(stTitles);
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
        foreach (UIElement e in new UIElement[] { bar, chips, graph, spikesHeading, spikes }) e.Visibility = temps ? Visibility.Visible : Visibility.Collapsed;
        foreach (UIElement e in new UIElement[] { stabilityHead, stability }) e.Visibility = temps ? Visibility.Collapsed : Visibility.Visible;
        var heights = temps
            ? new[] { GridLength.Auto, GridLength.Auto, new GridLength(3, GridUnitType.Star), GridLength.Auto, new GridLength(2, GridUnitType.Star), new GridLength(0), new GridLength(0) }
            : new[] { new GridLength(0), new GridLength(0), new GridLength(0), new GridLength(0), new GridLength(0), GridLength.Auto, new GridLength(1, GridUnitType.Star) };
        for (int i = 0; i < heights.Length; i++) RowDefinitions[i].Height = heights[i];
        spikesDue = true; _ = RefreshAsync();
    }

    /// PC-20: stability log state for the Performance card and tab label.
    internal StabilityStatus StabilityState => stabilityWatcher?.Status ?? StabilityStatus.Loading;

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
            if (now != null && (historyStale || pinned == null && Environment.TickCount64 - lastHistory >= every))
            {
                historyStale = false; lastHistory = Environment.TickCount64;
                var m = Measures[measure]; var to = DateTimeOffset.UtcNow; var from = to - span;
                var asked = pinned;
                if (asked is { } held) { from = DateTimeOffset.FromUnixTimeMilliseconds(held.From); to = DateTimeOffset.FromUnixTimeMilliseconds(held.To); }
                try
                {
                    var requests = m.Series.Select(s => HardwareClient.HistoryAsync(s.Metric, from, to, cancel.Token)).ToArray();
                    // THERM-33: the events of the range; a service without a timeline shows none.
                    HardwareEvent[] timeline;
                    try { timeline = await HardwareClient.TimelineAsync(from, to, cancel.Token); }
                    catch (InvalidOperationException) { timeline = []; }
                    var data = await Task.WhenAll(requests);
                    // A zoom made or reset while these were read pins another range: drop them and read that one (issue 106).
                    if (pinned != asked) historyStale = true;
                    else
                    {
                        chart.Set(m.Series.Select((s, i) => new ThermalsChart.Series(s.Label, s.Brush, data[i])).ToArray(), timeline, from, to, m.Unit);
                        ShowSummary();
                    }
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
        Add("CPU " + ThermalsMetrics.Temp(r.CpuTemp), Tone(r.CpuTemp, settings.CpuHot, "Accent"), now.MissingCpuTempHint);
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

    /// THERM-33 (THRM HistorySummary): each series' peak and average over the shown span, or that it has no data yet.
    void ShowSummary()
    {
        summary.Children.Clear();
        foreach (var (label, brush, peak, average) in chart.Summary())
        {
            string text = peak is { } p && average is { } a ? $"{label} peak {chart.Value(p)} · avg {chart.Value(a)}" : $"{label}: no data yet";
            summary.Children.Add(PerformanceDetailBar.Chip(text, brush));
        }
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
        // PC-20: the Stability events tab itself tells none, not readable and only a part apart.
        if (stabilityStatus != null)
        {
            string msg = stabilityWatcher.Status switch
            {
                StabilityStatus.Unreadable => "The System log could not be read",
                StabilityStatus.Partial => "Only a part could be read",
                StabilityStatus.Ready when events.Length == 0 => "No stability events in the last 7 days",
                _ => null,
            };
            stabilityStatus.Text = msg ?? "";
            stabilityStatus.Visibility = msg != null ? Visibility.Visible : Visibility.Collapsed;
        }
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
    internal bool ChartShownForVerification => graph.Visibility == Visibility.Visible;
    internal ThermalsChart ChartForVerification => chart;
    internal string[] SummaryForVerification => summary.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text).ToArray();
    internal bool ResetZoomShownForVerification => resetZoom.Visibility == Visibility.Visible;
    internal void RangeForVerification(int index) => range.SelectedIndex = index;
    internal void ResetZoomForVerification() => resetZoom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal bool StabilityShownForVerification => stability.Visibility == Visibility.Visible;
    internal async Task RefreshForVerificationAsync() { historyStale = true; spikesDue = true; await RefreshAsync(); }
#else
    const bool Verifying = false;
#endif
}
