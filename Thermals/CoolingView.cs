using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer.Thermals;

// THERM-19: the fan curve editor in the Thermals graph's style (NET-54): the curve as a soft Accent area with its points,
// the learned adjustment (THRM's offsets) dashed in TransferWarn, the live control temperature and commanded speed as a
// dashed marker, the scale at the top left and the hovered point's values at the top centre. Drag a point to move it
// (whole degrees, 50 RPM steps, kept between its neighbours); double-click empty space adds a point; right-click removes one.
internal sealed class CoolerCurveChart : FrameworkElement
{
    const double Head = 26, Axis = 18, Left = 0, MinTemp = 20, MaxTemp = 110, Hit = 9;
    int[][] points = [];
    int[] offsets = [];
    int? dragging, hover;
    (int Temp, int Rpm)? live;
    internal event Action Changed;
    internal int[][] Points => points.Select(p => p.ToArray()).ToArray();
    internal int PointCount => points.Length;
    internal (int Temp, int Rpm)? Live => live;

    internal CoolerCurveChart() { Focusable = true; ClipToBounds = true; Cursor = Cursors.Cross; MinHeight = 180; AutomationProperties.SetName(this, "Fan curve"); }

    internal void Set(int[][] curve, int[] learned)
    {
        if (dragging != null) return;
        points = curve.Select(p => p.ToArray()).ToArray(); offsets = learned ?? [];
        InvalidateVisual();
    }
    internal void SetLive((int Temp, int Rpm)? value) { if (live != value) { live = value; InvalidateVisual(); } }

    Rect Plot => new(Left, Head, Math.Max(0, ActualWidth - Left), Math.Max(0, ActualHeight - Head - Axis));
    double X(double temp) => Plot.Left + (temp - MinTemp) / (MaxTemp - MinTemp) * Plot.Width;
    double Y(double rpm) => Plot.Bottom - Math.Clamp(rpm / CoolerClient.MaxRpm, 0, 1) * Plot.Height;
    double Temp(double x) => MinTemp + (x - Plot.Left) / Math.Max(1, Plot.Width) * (MaxTemp - MinTemp);
    double Rpm(double y) => (Plot.Bottom - y) / Math.Max(1, Plot.Height) * CoolerClient.MaxRpm;
    Brush Find(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    int? Near(Point at)
    {
        for (int i = 0; i < points.Length; i++)
            if (Math.Abs(X(points[i][0]) - at.X) <= Hit && Math.Abs(Y(points[i][1]) - at.Y) <= Hit) return i;
        return null;
    }

    /// The point i moved to (temp, rpm): whole degrees between its neighbours, 50 RPM steps, never below the previous
    /// point's speed or above the next one's (THRM's rules: temperatures rising, speeds not falling).
    internal void Move(int i, double temp, double rpm)
    {
        int lowT = i > 0 ? points[i - 1][0] + 1 : 0, highT = i < points.Length - 1 ? points[i + 1][0] - 1 : 110;
        int lowR = i > 0 ? points[i - 1][1] : 0, highR = i < points.Length - 1 ? points[i + 1][1] : CoolerClient.MaxRpm;
        points[i][0] = (int)Math.Clamp(Math.Round(temp), lowT, Math.Max(lowT, highT));
        points[i][1] = (int)Math.Clamp(Math.Round(rpm / 50) * 50, lowR, Math.Max(lowR, highR));
        offsets = [];
        InvalidateVisual(); Changed?.Invoke();
    }

    internal bool Add(double temp, double rpm)
    {
        if (points.Length >= 32) return false;
        int t = (int)Math.Round(temp);
        if (t < 0 || t > 110 || points.Any(p => p[0] == t)) return false;
        int index = points.TakeWhile(p => p[0] < t).Count();
        int lowR = index > 0 ? points[index - 1][1] : 0, highR = index < points.Length ? points[index][1] : CoolerClient.MaxRpm;
        int r = (int)Math.Clamp(Math.Round(rpm / 50) * 50, lowR, Math.Max(lowR, highR));
        points = [.. points.Take(index), new[] { t, r }, .. points.Skip(index)];
        offsets = [];
        InvalidateVisual(); Changed?.Invoke();
        return true;
    }

    internal bool Remove(int i)
    {
        if (points.Length <= 2 || i < 0 || i >= points.Length) return false;
        points = points.Where((_, k) => k != i).ToArray();
        offsets = [];
        InvalidateVisual(); Changed?.Invoke();
        return true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var at = e.GetPosition(this);
        if (e.ClickCount == 2 && Near(at) == null) { Add(Temp(at.X), Rpm(at.Y)); e.Handled = true; return; }
        if (Near(at) is int i) { dragging = i; CaptureMouse(); Focus(); e.Handled = true; }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var at = e.GetPosition(this);
        if (dragging is int i && e.LeftButton == MouseButtonState.Pressed) { Move(i, Temp(at.X), Rpm(at.Y)); return; }
        var near = Near(at);
        Cursor = near != null ? Cursors.Hand : Cursors.Cross;
        if (near != hover) { hover = near; InvalidateVisual(); }
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { base.OnMouseLeftButtonUp(e); if (dragging != null) { dragging = null; ReleaseMouseCapture(); InvalidateVisual(); } }
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (Near(e.GetPosition(this)) is int i) { Remove(i); e.Handled = true; }
    }
    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); if (dragging == null) { hover = null; InvalidateVisual(); } }

    /// THRM's effective curve: the learned offsets (when given) added per point, kept within the curve's own range and
    /// never falling. Shown only; the service applies its own copy (CoolerControl.Target).
    int[][] Effective()
    {
        if (offsets.Length != points.Length || offsets.All(o => o == 0) || points.Length == 0) return null;
        int min = points.Min(p => p[1]), max = points.Max(p => p[1]);
        var result = new int[points.Length][];
        for (int i = 0; i < points.Length; i++)
        {
            result[i] = [points[i][0], Math.Clamp(points[i][1] + Math.Clamp(offsets[i], -600, 600), min, max)];
            if (i > 0 && result[i][1] < result[i - 1][1]) result[i][1] = result[i - 1][1];
        }
        return result;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (ActualWidth < 120 || ActualHeight < 80 || points.Length < 2) return;
        var plot = Plot;
        var muted = Find("Muted", Brushes.Gray); var ink = Find("Palette.E8EEF6", Brushes.White);
        var accent = Find("Accent", Brushes.SteelBlue); var warn = Find("TransferWarn", Brushes.Orange);
        var grid = new Pen(NetworkChart.Tint(muted, 0x2A), 1);
        for (int rpm = 0; rpm <= CoolerClient.MaxRpm; rpm += 1000) dc.DrawLine(grid, new(plot.Left, Y(rpm)), new(plot.Right, Y(rpm)));
        for (int t = 30; t <= 110; t += 10)
        {
            dc.DrawLine(grid, new(X(t), plot.Bottom), new(X(t), plot.Bottom + 3));
            string label = t + "°C";
            NetworkChart.DrawText(this, dc, label, new(Math.Clamp(X(t) - NetworkChart.MeasureText(this, label, 10) / 2, 0, Math.Max(0, ActualWidth - 30)), plot.Bottom + 2), muted, 10);
        }
        Point P(int[] p) => new(X(p[0]), Y(p[1]));
        // The area from the left edge (the first point's speed below it) to the right edge (the last point's above it).
        var area = new StreamGeometry();
        using (var g = area.Open())
        {
            g.BeginFigure(new(plot.Left, plot.Bottom), true, true);
            g.LineTo(new(plot.Left, Y(points[0][1])), true, false);
            foreach (var p in points) g.LineTo(P(p), true, false);
            g.LineTo(new(plot.Right, Y(points[^1][1])), true, false);
            g.LineTo(new(plot.Right, plot.Bottom), true, false);
        }
        area.Freeze();
        dc.PushClip(new RectangleGeometry(plot));
        dc.DrawGeometry(NetworkChart.Tint(accent, 0x55), null, area);
        var line = new Pen(accent, 2);
        dc.DrawLine(line, new(plot.Left, Y(points[0][1])), P(points[0]));
        for (int i = 1; i < points.Length; i++) dc.DrawLine(line, P(points[i - 1]), P(points[i]));
        dc.DrawLine(line, P(points[^1]), new(plot.Right, Y(points[^1][1])));
        if (Effective() is { } learned)
        {
            var dashed = new Pen(warn, 1.5) { DashStyle = DashStyles.Dash };
            for (int i = 1; i < learned.Length; i++) dc.DrawLine(dashed, P(learned[i - 1]), P(learned[i]));
        }
        if (live is { } now)
        {
            var marker = new Pen(NetworkChart.Tint(ink, 0x90), 1) { DashStyle = DashStyles.Dash };
            dc.DrawLine(marker, new(X(now.Temp), plot.Top), new(X(now.Temp), plot.Bottom));
            if (now.Rpm >= 0) dc.DrawEllipse(warn, null, new(X(now.Temp), Y(now.Rpm)), 4, 4);
        }
        dc.Pop();
        for (int i = 0; i < points.Length; i++)
        {
            bool on = i == hover || i == dragging;
            dc.DrawEllipse(on ? accent : Find("Palette.1C2029", Brushes.Black), new Pen(accent, 2), P(points[i]), on ? 6 : 4.5, on ? 6 : 4.5);
        }
        NetworkChart.DrawText(this, dc, CoolerClient.MaxRpm.ToString("N0", CultureInfo.CurrentCulture) + " RPM", new(0, 5), muted, 11);
        // The speeds between 0 and the top, each just above its grid line.
        for (int rpm = 1000; rpm < CoolerClient.MaxRpm; rpm += 1000) NetworkChart.DrawText(this, dc, rpm.ToString("N0", CultureInfo.CurrentCulture), new(plot.Left + 4, Y(rpm) - 15), muted, 10);
        string head = (hover ?? dragging) is int h && h < points.Length
            ? $"{points[h][0]}°C · {points[h][1].ToString("N0", CultureInfo.CurrentCulture)} RPM"
            : live is { } l ? $"Now {l.Temp}°C" + (l.Rpm >= 0 ? $" · {l.Rpm.ToString("N0", CultureInfo.CurrentCulture)} RPM" : "") : null;
        if (head != null) NetworkChart.DrawText(this, dc, head, new(Math.Max(0, plot.Width / 2 - NetworkChart.MeasureText(this, head, 12) / 2), 4), ink, 12);
    }
}

// THERM-19: the Thermals page's Cooling tab. The hardware service controls the cooler (THERM-14..16); this view reads
// cooler_status once a second while shown and sends each change as cooler_set or cooler_curve. Modes in the Protect-style
// pill (curve, gear, fixed speed), the state as chips, the curve editor, the gear and level pills, the fixed speed, the
// lights and the device options; every answer is a chip (applied, saved for later, or the service's refusal).
internal sealed class CoolingView : Grid
{
    static readonly (string Id, string Glyph, string Label)[] ModeTabs = [("curve", "", "Fan curve"), ("gear", "", "Gear"), ("fixed", "", "Fixed speed")];
    readonly CheckBox enable = new() { Content = "Pathweft controls the cooler", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 16, 6) };
    readonly Button import = new() { Content = "Import THRM settings", Margin = new(8, 0, 0, 6), VerticalAlignment = VerticalAlignment.Center };
    // THERM-29: Connect and Disconnect, as THRM's buttons; Disconnect keeps the cooler closed until Connect.
    // THERM-30: the cooler's own description (THRM's device information), shown on request.
    readonly Button deviceInfo = new() { Content = "Device information", Margin = new(0, 2, 8, 6), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    readonly Button deviceRefresh = new() { Content = "Refresh", Margin = new(0, 4, 0, 6), HorizontalAlignment = HorizontalAlignment.Left };
    readonly Grid deviceGrid = new();
    readonly StackPanel devicePanel = new() { Visibility = Visibility.Collapsed, Margin = new(0, 0, 0, 6) };
    string[] deviceRows = [];
    readonly Button connection = new() { Content = "Disconnect", Margin = new(8, 0, 0, 6), VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    readonly Button[] modeButtons;
    readonly WrapPanel chips = new() { Margin = new(0, 2, 0, 6) };
    readonly WrapPanel result = new() { Margin = new(0, 0, 0, 4) };
    readonly ContentControl body = new();
    // Curve
    readonly CoolerCurveChart chart = new();
    readonly ComboBox profile = new() { MinWidth = 140, Margin = new(0, 0, 8, 6), DisplayMemberPath = "Name" };
    readonly Button[] sourceButtons;
    readonly Button save = new() { Content = "Save curve", Margin = new(0, 0, 8, 6) }, revert = new() { Content = "Undo changes", Margin = new(0, 0, 8, 6) },
        newCurve = new() { Content = "New curve", Margin = new(0, 0, 8, 6) }, deleteCurve = new() { Content = "Delete curve", Margin = new(0, 0, 8, 6) };
    readonly Grid curvePanel = new();
    // THERM-26: learning from steady temperatures.
    readonly CheckBox learning = new() { Content = "Learn from the temperatures", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 6) };
    readonly Button[] biasButtons;
    readonly Border biasPill;
    readonly Button resetLearning = new() { Content = "Forget learned", Margin = new(0, 0, 8, 6) };
    // THERM-31: the curve's own target temperature, and the Sensors panel (THRM's temperature selection and sampling).
    readonly ComboBox targetTemp = new() { MinWidth = 110, Margin = new(0, 0, 8, 6), DisplayMemberPath = "Name" };
    readonly Button sensorsButton = new() { Content = "Sensors", Margin = new(0, 2, 8, 6), HorizontalAlignment = HorizontalAlignment.Left };
    readonly StackPanel sensorsPanel = new() { Visibility = Visibility.Collapsed, Margin = new(0, 0, 0, 6) };
    readonly WrapPanel cpuSensorRows = new() { Margin = new(0, 0, 0, 4) };
    readonly Dictionary<string, CheckBox> cpuChecks = new(StringComparer.OrdinalIgnoreCase);
    readonly ComboBox gpuCard = new() { MinWidth = 180, Margin = new(0, 0, 8, 6), DisplayMemberPath = "Name" },
        gpuSensor = new() { MinWidth = 180, Margin = new(0, 0, 8, 6), DisplayMemberPath = "Name" },
        updateEvery = new() { MinWidth = 110, Margin = new(0, 0, 8, 6), DisplayMemberPath = "Name" },
        smoothing = new() { MinWidth = 150, Margin = new(0, 0, 8, 6), DisplayMemberPath = "Name" };
    readonly CheckBox readGpu = new() { Content = "Read the graphics card", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 16, 6) },
        filterSpikes = new() { Content = "Ignore short spikes", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 16, 6) };
    string sensorShape;
    // Gear
    readonly Button[] gearButtons, levelButtons;
    readonly StackPanel gearPanel = new();
    // Fixed
    readonly Slider speed = new() { Minimum = 0, Maximum = CoolerClient.MaxRpm, TickFrequency = 100, IsSnapToTickEnabled = true, Width = 320, VerticalAlignment = VerticalAlignment.Center, SmallChange = 100, LargeChange = 500 };
    readonly TextBlock speedText = new() { MinWidth = 90, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 10, 0) };
    readonly Button setSpeed = new() { Content = "Set speed", VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel fixedPanel = new();
    // Lights and device
    readonly ComboBox lights = new() { MinWidth = 150, Margin = new(0, 0, 8, 6), DisplayMemberPath = "Name" };
    readonly Slider brightness = new() { Minimum = 0, Maximum = 100, TickFrequency = 5, IsSnapToTickEnabled = true, Width = 160, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 6) };
    readonly TextBlock brightnessText = new() { MinWidth = 40, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 6) };
    readonly Button[] speedButtons;
    readonly Border speedPill;
    readonly TextBox colours = new() { MinWidth = 200, Margin = new(0, 0, 8, 6), VerticalAlignment = VerticalAlignment.Center };
    readonly WrapPanel bands = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox gearLight = new() { Content = "Gear light", Margin = new(0, 3, 16, 3) }, powerOn = new() { Content = "Start with the PC", Margin = new(0, 3, 16, 3) },
        sleepOff = new() { Content = "Fan and lights off while asleep", Margin = new(0, 3, 16, 3) },
        laptopFollow = new() { Content = "Laptop fans follow the cooler", Margin = new(0, 3, 16, 3), Visibility = Visibility.Collapsed },
        followButton = new() { Content = "Follow the cooler's button", Margin = new(0, 3, 16, 3) };
    readonly ComboBox startStop = new() { MinWidth = 130, Margin = new(0, 0, 8, 0), DisplayMemberPath = "Name" };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) }, brightnessDelay = new() { Interval = TimeSpan.FromMilliseconds(450) };
    CoolerInfo info;
    string shownConfig;
    bool busy, filling, dirty, deviceLoading;
    string mode = "curve";

    internal CoolingView()
    {
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            RowDefinitions.Add(new() { Height = h });

        // Row 0: the switch, the mode pill and Import.
        var bar = new WrapPanel();
        AutomationProperties.SetName(enable, "Pathweft controls the cooler");
        enable.ToolTip = "The hardware service drives the cooler's fan and lights. THRM must be closed first.";
        enable.Click += (_, _) => _ = Send(new { enabled = enable.IsChecked == true });
        bar.Children.Add(enable);
        modeButtons = ModeTabs.Select(m =>
        {
            var b = PerformancePanel.NetworkSegment(new Button(), m.Glyph, m.Label, "Cooler mode: " + m.Label);
            b.Click += (_, _) => { ShowMode(m.Id); _ = Send(new { mode = m.Id }); };
            return b;
        }).ToArray();
        var pill = PerformancePanel.NetworkPill(modeButtons); pill.Margin = new(0, 0, 12, 6); pill.HorizontalAlignment = HorizontalAlignment.Left;
        bar.Children.Add(pill);
        import.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(import, "Import THRM settings");
        import.ToolTip = "Reads THRM's settings (curves, learned adjustments, gears, lights, options) and keeps the on or off state";
        import.Click += (_, _) => _ = Import();
        // The switch and the mode at the left, Import THRM settings at the right (owner, 2026-12-15).
        var top = new DockPanel();
        DockPanel.SetDock(import, Dock.Right); import.VerticalAlignment = VerticalAlignment.Top;
        connection.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(connection, "Connect or disconnect the cooler");
        connection.Click += (_, _) => _ = Send(new { connection = info?.State == "connected" ? "disconnect" : "connect" });
        DockPanel.SetDock(connection, Dock.Right);
        top.Children.Add(import); top.Children.Add(connection); top.Children.Add(bar);
        Children.Add(top);
        AutomationProperties.SetName(chips, "Cooler state"); SetRow(chips, 1); Children.Add(chips);
        AutomationProperties.SetName(result, "Cooler change result"); SetRow(result, 2); Children.Add(result);

        // Curve panel: its toolbar, then the editor.
        curvePanel.RowDefinitions.Add(new() { Height = GridLength.Auto }); curvePanel.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var tools = new WrapPanel();
        profile.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(profile, "Fan curve"); profile.ToolTip = "The active fan curve";
        profile.SelectionChanged += (_, _) => { if (!filling && profile.SelectedItem is CoolerCurveInfo c) { dirty = false; _ = Send(new { profile = c.Id }); } };
        tools.Children.Add(profile);
        sourceButtons = new[] { ("max", "Hottest"), ("cpu", "CPU"), ("gpu", "GPU") }.Select(s =>
        {
            var b = PerformancePanel.NetworkSegment(new Button(), "", s.Item2, "Curve temperature: " + s.Item2);
            b.ToolTip = s.Item1 == "max" ? "The hotter of the CPU and the GPU" : "The " + s.Item2 + " temperature (the other when it cannot be read)";
            b.Click += (_, _) => _ = Send(new { temp_source = s.Item1 });
            return b;
        }).ToArray();
        var sources = PerformancePanel.NetworkPill(sourceButtons); sources.Margin = new(0, 0, 8, 6);
        tools.Children.Add(sources);
        foreach (var b in new[] { save, revert, newCurve, deleteCurve }) { b.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(b, (string)b.Content); tools.Children.Add(b); }
        save.ToolTip = "Sends the edited curve to the cooler"; revert.ToolTip = "Back to the saved curve";
        newCurve.ToolTip = "A copy of this curve as a new one"; deleteCurve.ToolTip = "Removes this curve";
        save.Click += (_, _) => _ = SaveCurve();
        revert.Click += (_, _) => { dirty = false; shownConfig = null; Fill(); };
        newCurve.Click += (_, _) => _ = Curve(new { name = "Curve " + ((info?.Config?.Profiles.Length ?? 0) + 1), points = chart.Points, activate = true });
        deleteCurve.Click += (_, _) => { if (info?.Config?.Active is { } c) _ = Curve(new { profile = c.Id, delete = true }); };
        // THERM-26: learning (THRM's smart control): the switch, the bias and Forget learned, in the curve's toolbar.
        AutomationProperties.SetName(learning, "Learn from the temperatures");
        learning.ToolTip = "When a temperature holds steady, Pathweft nudges that curve point's speed: up when it is above the target temperature, down when it is well below. The learned curve shows dashed";
        learning.Click += (_, _) => _ = Send(new { learning = learning.IsChecked == true });
        tools.Children.Add(learning);
        targetTemp.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(targetTemp, "Target temperature");
        targetTemp.ToolTip = "The temperature this curve aims for: learning speeds up above it and slows down well below it, and the spike filter measures from it";
        for (int c = 45; c <= 90; c++) targetTemp.Items.Add(new Choice(c.ToString(CultureInfo.InvariantCulture), $"Target {c}°C"));
        targetTemp.SelectionChanged += (_, _) => { if (!filling && targetTemp.SelectedItem is Choice c) _ = Send(new { target_temp = int.Parse(c.Id, CultureInfo.InvariantCulture) }); };
        tools.Children.Add(targetTemp);
        biasButtons = new[] { ("balanced", "Balanced", "Learns both faster and slower speeds"), ("cooling", "Cooler", "Learns only faster speeds"), ("quiet", "Quieter", "Learns only slower speeds") }.Select(b =>
        {
            var button = PerformancePanel.NetworkSegment(new Button(), "", b.Item2, "Learning: " + b.Item2);
            button.ToolTip = b.Item3;
            button.Click += (_, _) => _ = Send(new { learning_bias = b.Item1 });
            return button;
        }).ToArray();
        biasPill = PerformancePanel.NetworkPill(biasButtons); biasPill.Margin = new(0, 0, 8, 6);
        tools.Children.Add(biasPill);
        resetLearning.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(resetLearning, "Forget learned");
        resetLearning.ToolTip = "Clears this curve's learned adjustments";
        resetLearning.Click += (_, _) => _ = Send(new { reset_learning = true });
        tools.Children.Add(resetLearning);
        curvePanel.Children.Add(tools);
        chart.ToolTip = "Drag a point to change it; double-click to add one; right-click a point to remove it";
        chart.Changed += () => { dirty = true; Buttons(); };
        SetRow(chart, 1); curvePanel.Children.Add(chart);

        // Gear panel: the gear and level pills.
        gearButtons = CoolerClient.Gears.Select((g, i) =>
        {
            var b = PerformancePanel.NetworkSegment(new Button(), "", CoolerClient.GearNames[i], "Gear: " + CoolerClient.GearNames[i]);
            b.Click += (_, _) => _ = Send(new { gear = g });
            return b;
        }).ToArray();
        levelButtons = CoolerClient.Levels.Select(l =>
        {
            var b = PerformancePanel.NetworkSegment(new Button(), "", CoolerClient.LevelName(l), "Level: " + CoolerClient.LevelName(l));
            b.Click += (_, _) => _ = Send(new { level = l });
            return b;
        }).ToArray();
        var gearPill = PerformancePanel.NetworkPill(gearButtons); gearPill.HorizontalAlignment = HorizontalAlignment.Left; gearPill.Margin = new(0, 0, 0, 8);
        var levelPill = PerformancePanel.NetworkPill(levelButtons); levelPill.HorizontalAlignment = HorizontalAlignment.Left;
        gearPanel.Children.Add(gearPill); gearPanel.Children.Add(levelPill);

        // Fixed panel: the speed slider and Set speed.
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        AutomationProperties.SetName(speed, "Fixed fan speed");
        speed.ValueChanged += (_, _) => speedText.Text = ((int)speed.Value).ToString("N0", CultureInfo.CurrentCulture) + " RPM";
        setSpeed.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(setSpeed, "Set speed");
        setSpeed.Click += (_, _) => _ = Send(new { rpm = (int)speed.Value });
        speedText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        row.Children.Add(speed); row.Children.Add(speedText); row.Children.Add(setSpeed);
        fixedPanel.Children.Add(row);
        SetRow(body, 3); Children.Add(body);

        // Row 4: lights and the device options.
        var lower = new StackPanel { Margin = new(0, 10, 0, 0) };
        lower.Children.Add(Label("Lights"));
        var lightRow = new WrapPanel();
        lights.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(lights, "Light mode");
        foreach (var l in CoolerClient.Lights) lights.Items.Add(new Choice(l.Id, l.Name));
        lights.SelectionChanged += (_, _) => { if (!filling && lights.SelectedItem is Choice c) _ = Send(new { lights = c.Id }); };
        lightRow.Children.Add(lights);
        AutomationProperties.SetName(brightness, "Light brightness"); brightness.ToolTip = "Brightness";
        brightness.ValueChanged += (_, _) => { brightnessText.Text = (int)brightness.Value + "%"; if (!filling) { brightnessDelay.Stop(); brightnessDelay.Start(); } };
        brightnessText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        brightnessDelay.Tick += (_, _) => { brightnessDelay.Stop(); _ = Send(new { brightness = (int)brightness.Value }); };
        lightRow.Children.Add(brightness); lightRow.Children.Add(brightnessText);
        speedButtons = new[] { ("slow", "Slow"), ("medium", "Medium"), ("fast", "Fast") }.Select(s =>
        {
            var b = PerformancePanel.NetworkSegment(new Button(), "", s.Item2, "Light speed: " + s.Item2);
            b.Click += (_, _) => _ = Send(new { light_speed = s.Item1 });
            return b;
        }).ToArray();
        speedPill = PerformancePanel.NetworkPill(speedButtons); speedPill.Margin = new(0, 0, 8, 6);
        lightRow.Children.Add(speedPill);
        AutomationProperties.SetName(colours, "Light colours"); colours.ToolTip = "Hex colours separated by spaces, such as FF0000 00FF00 0080FF; Enter applies";
        colours.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; SendColours(); } };
        lightRow.Children.Add(colours);
        AutomationProperties.SetName(bands, "Temperature colour bands");
        bands.ToolTip = "The firmware's colour preset from each temperature; set by Import THRM settings or an agent's set_cooler";
        lightRow.Children.Add(bands);
        lower.Children.Add(lightRow);
        lower.Children.Add(Label("Cooler"));
        var device = new WrapPanel();
        gearLight.ToolTip = "The light that shows the gear on the cooler"; powerOn.ToolTip = "The cooler starts its fan when the PC powers on";
        sleepOff.ToolTip = "Before sleep the fan stops and the lights go off; on wake Pathweft takes control again";
        gearLight.Click += (_, _) => _ = Send(new { gear_light = gearLight.IsChecked == true });
        powerOn.Click += (_, _) => _ = Send(new { power_on_start = powerOn.IsChecked == true });
        sleepOff.Click += (_, _) => _ = Send(new { suspend_turn_off = sleepOff.IsChecked == true });
        // THERM-29 (THRM ignoreDeviceOnReconnect, inverted; off by default as THRM's default).
        followButton.ToolTip = "When you pick a gear with the cooler's own button while the fan curve runs, Pathweft turns its curve off and keeps that gear. Off: the curve takes the fan back at once";
        followButton.Click += (_, _) => _ = Send(new { follow_cooler_button = followButton.IsChecked == true });
        // THERM-24: a Lenovo laptop's own fans run at the same share of their top speed as the cooler (off by default).
        laptopFollow.ToolTip = "The laptop's own fans run at the same share of their top speed as the cooler (80% of the cooler's top speed on its power now sets them to 80% of theirs); on the fan curve each step of the laptop's one fan table follows the hotter of its CPU and GPU temperatures. Works while the laptop is in its Custom power mode; turning it off puts the laptop's earlier fan table back";
        laptopFollow.Click += (_, _) => _ = Send(new { laptop_follow = laptopFollow.IsChecked == true });
        foreach (var b in new[] { gearLight, powerOn, sleepOff, followButton, laptopFollow }) { AutomationProperties.SetName(b, (string)b.Content); device.Children.Add(b); }
        startStop.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(startStop, "Smart start and stop");
        startStop.ToolTip = "The cooler's own start and stop with the PC";
        foreach (var (id, name) in new[] { ("off", "Smart start/stop off"), ("immediate", "Start/stop at once"), ("delayed", "Start/stop delayed") }) startStop.Items.Add(new Choice(id, name));
        startStop.SelectionChanged += (_, _) => { if (!filling && startStop.SelectedItem is Choice c) _ = Send(new { smart_start_stop = c.Id }); };
        device.Children.Add(startStop);
        lower.Children.Add(device);
        deviceInfo.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(deviceInfo, "Device information");
        deviceInfo.ToolTip = "What the cooler reports about itself: firmware, identity, gear speeds and work state";
        deviceInfo.Click += (_, _) =>
        {
            bool show = devicePanel.Visibility != Visibility.Visible;
            devicePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) _ = LoadDeviceAsync(false);
        };
        deviceRefresh.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(deviceRefresh, "Refresh device information");
        deviceRefresh.ToolTip = "Reads everything from the cooler again";
        deviceRefresh.Click += (_, _) => _ = LoadDeviceAsync(true);
        deviceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        deviceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        devicePanel.Children.Add(deviceGrid);
        devicePanel.Children.Add(deviceRefresh);
        var deviceButtons = new WrapPanel();
        deviceButtons.Children.Add(deviceInfo);
        sensorsButton.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(sensorsButton, "Sensors");
        sensorsButton.ToolTip = "Which temperatures the curve follows and how often they are read";
        sensorsButton.Click += (_, _) => { sensorsPanel.Visibility = sensorsPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; sensorShape = null; FillSensors(); };
        deviceButtons.Children.Add(sensorsButton);
        lower.Children.Add(deviceButtons);
        lower.Children.Add(devicePanel);
        BuildSensors();
        lower.Children.Add(sensorsPanel);
        SetRow(lower, 4); Children.Add(lower);

        ShowMode("curve");
        timer.Tick += (_, _) => _ = RefreshAsync();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { timer.Start(); _ = RefreshAsync(); }
            else timer.Stop();
        };
    }

    internal sealed record Choice(string Id, string Name);

    /// THERM-31: CPU sensors (several are averaged; none is the CPU package), the graphics card and its sensor, Read the
    /// graphics card, the update interval, smoothing and the spike filter.
    void BuildSensors()
    {
        AutomationProperties.SetName(cpuSensorRows, "CPU sensors");
        sensorsPanel.Children.Add(Label("CPU sensors the curve follows"));
        sensorsPanel.Children.Add(cpuSensorRows);
        var gpuRow = new WrapPanel();
        gpuCard.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(gpuCard, "Graphics card");
        gpuCard.ToolTip = "The graphics card whose temperatures Pathweft reads";
        gpuCard.SelectionChanged += (_, _) => { if (!filling && gpuCard.SelectedItem is Choice c) _ = Send(new { gpu_device = c.Id }); };
        gpuSensor.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(gpuSensor, "Graphics card sensor");
        gpuSensor.ToolTip = "The graphics card temperature the curve follows";
        gpuSensor.SelectionChanged += (_, _) => { if (!filling && gpuSensor.SelectedItem is Choice c) _ = Send(new { gpu_sensor = c.Id }); };
        AutomationProperties.SetName(readGpu, "Read the graphics card");
        readGpu.ToolTip = "Off: the graphics card is not read at all, so a sleeping laptop graphics card stays asleep; the curve then follows the CPU";
        readGpu.Click += (_, _) => _ = Send(new { read_gpu = readGpu.IsChecked == true });
        gpuRow.Children.Add(gpuCard); gpuRow.Children.Add(gpuSensor); gpuRow.Children.Add(readGpu);
        sensorsPanel.Children.Add(gpuRow);
        var sampling = new WrapPanel();
        updateEvery.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(updateEvery, "Update interval");
        updateEvery.ToolTip = "How often the curve decides the fan speed";
        for (int n = 1; n <= 10; n++) updateEvery.Items.Add(new Choice(n.ToString(CultureInfo.InvariantCulture), $"Every {n} s"));
        updateEvery.SelectionChanged += (_, _) => { if (!filling && updateEvery.SelectedItem is Choice c) _ = Send(new { update_seconds = int.Parse(c.Id, CultureInfo.InvariantCulture) }); };
        smoothing.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(smoothing, "Smoothing");
        smoothing.ToolTip = "How many readings the curve's temperature averages over";
        for (int n = 1; n <= 20; n++) smoothing.Items.Add(new Choice(n.ToString(CultureInfo.InvariantCulture), n == 1 ? "No smoothing" : $"Average of {n} readings"));
        smoothing.SelectionChanged += (_, _) => { if (!filling && smoothing.SelectedItem is Choice c) _ = Send(new { samples = int.Parse(c.Id, CultureInfo.InvariantCulture) }); };
        AutomationProperties.SetName(filterSpikes, "Ignore short spikes");
        filterSpikes.ToolTip = "A single jump in temperature that falls back at once does not move the fan";
        filterSpikes.Click += (_, _) => _ = Send(new { filter_spikes = filterSpikes.IsChecked == true });
        sampling.Children.Add(updateEvery); sampling.Children.Add(smoothing); sampling.Children.Add(filterSpikes);
        sensorsPanel.Children.Add(sampling);
    }

    /// Puts the sensor lists and settings into the Sensors panel; the rows are rebuilt only when the sensors or settings change.
    void FillSensors()
    {
        var cfg = info?.Config;
        var sensors = info?.Sensors;
        if (cfg == null || sensors == null || sensorsPanel.Visibility != Visibility.Visible) return;
        string shape = string.Join("|", sensors.Cpu.Select(s => s.Key)) + "#" + string.Join("|", sensors.Gpu.Select(s => s.Key)) + "#"
            + string.Join("|", sensors.Gpus.Select(g => g.Key)) + "#" + cfg.Raw.GetRawText();
        foreach (var (key, name, temp) in sensors.Cpu)
            if (cpuChecks.TryGetValue(key, out var box)) box.Content = $"{name}  {temp}°C";
        if (shape == sensorShape) return;
        sensorShape = shape;
        filling = true;
        try
        {
            cpuSensorRows.Children.Clear();
            cpuChecks.Clear();
            foreach (var (key, name, temp) in sensors.Cpu)
            {
                var box = new CheckBox { Content = $"{name}  {temp}°C", Margin = new(0, 3, 16, 3), IsChecked = cfg.CpuSensors.Contains(key, StringComparer.OrdinalIgnoreCase) };
                AutomationProperties.SetName(box, name);
                box.ToolTip = "Checked sensors are averaged; with none checked the curve follows the CPU package";
                box.Click += (_, _) => _ = Send(new { cpu_sensors = cpuChecks.Where(c => c.Value.IsChecked == true).Select(c => c.Key).ToArray() });
                cpuChecks[key] = box;
                cpuSensorRows.Children.Add(box);
            }
            gpuCard.Items.Clear();
            gpuCard.Items.Add(new Choice("auto", "Graphics card: automatic"));
            foreach (var (key, name) in sensors.Gpus) gpuCard.Items.Add(new Choice(key, name));
            gpuCard.SelectedItem = gpuCard.Items.Cast<Choice>().FirstOrDefault(c => c.Id.Equals(cfg.GpuDevice ?? "auto", StringComparison.OrdinalIgnoreCase)) ?? gpuCard.Items[0];
            gpuSensor.Items.Clear();
            gpuSensor.Items.Add(new Choice("auto", "GPU core"));
            foreach (var (key, name, _) in sensors.Gpu) gpuSensor.Items.Add(new Choice(key, name));
            if (cfg.GpuSensor != null && gpuSensor.Items.Cast<Choice>().All(c => !c.Id.Equals(cfg.GpuSensor, StringComparison.OrdinalIgnoreCase)))
                gpuSensor.Items.Add(new Choice(cfg.GpuSensor, cfg.GpuSensor[(cfg.GpuSensor.LastIndexOf('/') + 1)..]));
            gpuSensor.SelectedItem = gpuSensor.Items.Cast<Choice>().FirstOrDefault(c => c.Id.Equals(cfg.GpuSensor ?? "auto", StringComparison.OrdinalIgnoreCase));
            gpuCard.IsEnabled = gpuSensor.IsEnabled = cfg.ReadGpu;
            readGpu.IsChecked = cfg.ReadGpu;
            updateEvery.SelectedItem = updateEvery.Items.Cast<Choice>().FirstOrDefault(c => c.Id == cfg.UpdateSeconds.ToString(CultureInfo.InvariantCulture));
            smoothing.SelectedItem = smoothing.Items.Cast<Choice>().FirstOrDefault(c => c.Id == cfg.Samples.ToString(CultureInfo.InvariantCulture));
            filterSpikes.IsChecked = cfg.FilterSpikes;
        }
        finally { filling = false; }
    }

    /// THERM-30: fills the Device information rows; refresh reads them from the cooler again.
    async Task LoadDeviceAsync(bool refresh)
    {
        CoolerDeviceDetails details = null;
        string failure = null;
        deviceRefresh.IsEnabled = false;
        deviceLoading = true;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            details = await CoolerClient.DeviceAsync(refresh, cancel.Token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { failure = ex.Message; }
        finally { deviceRefresh.IsEnabled = true; deviceLoading = false; }
        var rows = new List<(string Label, string Value)>();
        if (details != null)
        {
            rows.AddRange(details.Rows);
            if (details.ReadAt is DateTimeOffset at) rows.Add(("Read at", at.ToLocalTime().ToString("T", CultureInfo.CurrentCulture)));
            if (details.Unanswered.Length > 0) rows.Add(("Not answered", string.Join(", ", details.Unanswered)));
        }
        else rows.Add(("Could not read", failure ?? "The hardware service did not answer"));
        deviceGrid.Children.Clear();
        deviceGrid.RowDefinitions.Clear();
        for (int i = 0; i < rows.Count; i++)
        {
            deviceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = rows[i].Label, Margin = new(0, 1, 16, 1) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
            var value = new TextBlock { Text = rows[i].Value, Margin = new(0, 1, 0, 1), TextWrapping = TextWrapping.Wrap };
            value.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
            SetRow(label, i); SetRow(value, i); SetColumn(value, 1);
            deviceGrid.Children.Add(label); deviceGrid.Children.Add(value);
        }
        deviceRows = rows.Select(r => r.Label + ": " + r.Value).ToArray();
        // The connection may have changed during the read: the status decides whether the panel stays.
        await RefreshAsync();
    }

    TextBlock Label(string text)
    {
        var t = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new(0, 6, 0, 6) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        return t;
    }

    void ShowMode(string id)
    {
        mode = id;
        for (int i = 0; i < modeButtons.Length; i++) modeButtons[i].Tag = ModeTabs[i].Id == id ? "on" : null;
        body.Content = id switch { "gear" => gearPanel, "fixed" => fixedPanel, _ => curvePanel };
        RowDefinitions[3].Height = id == "curve" ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
    }

    void Buttons()
    {
        var cfg = info?.Config;
        save.IsEnabled = revert.IsEnabled = dirty;
        deleteCurve.Visibility = cfg?.Profiles.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        newCurve.IsEnabled = cfg?.Profiles.Length < 16;
    }

    internal async Task RefreshAsync()
    {
        // Audit issue 80: no status poll queues behind a device read on the shared pipe (it could time out and hide the panel).
        if (busy || deviceLoading || !IsVisible && !ThermalsViewVerifying) return;
        busy = true;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            CoolerInfo now;
            try { now = await CoolerClient.StatusAsync(cancel.Token); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { now = null; }
            info = now;
            ShowChips();
            Fill();
            FillSensors();
        }
        finally { busy = false; }
    }

    static bool ThermalsViewVerifying =>
#if DEBUG
        ThermalsView.Verifying;
#else
        false;
#endif

    void ShowChips()
    {
        chips.Children.Clear();
        void Add(string text, string tone, string tip = null) { var chip = PerformanceDetailBar.Chip(text, tone); if (tip != null) chip.ToolTip = tip; chips.Children.Add(chip); }
        connection.Visibility = info is { Enabled: true, State: "connected" or "disconnected" or "no_device" } ? Visibility.Visible : Visibility.Collapsed;
        deviceInfo.Visibility = info?.State == "connected" ? Visibility.Visible : Visibility.Collapsed;
        if (info?.State != "connected") devicePanel.Visibility = Visibility.Collapsed;
        connection.Content = info?.State == "connected" ? "Disconnect" : "Connect";
        connection.ToolTip = info?.State == "connected" ? "Closes the cooler and leaves it as it is; Pathweft does not reconnect until you press Connect"
            : "Connects to the cooler now; if it fails, the reason shows below";
        if (info == null) { Add("Hardware service not running", "RiskHigh", HardwareClient.Shared.LastError); return; }
        string tone = info.State switch { "connected" => "NetworkAllowed", "thrm_running" or "no_device" => "TransferWarn", _ => "Muted" };
        Add(CoolerClient.StateText(info.State), tone, info.State == "thrm_running" ? "Close THRM: two programs must never drive the cooler at once" : null);
        if (info.Model != null) Add(info.Model, "Muted", info.Firmware != null ? "Firmware " + info.Firmware : null);
        string N(int v) => v.ToString("N0", CultureInfo.CurrentCulture);
        if (info.CurrentRpm is int rpm) Add("Fan " + N(rpm) + " RPM", "Accent");
        if (info.TargetRpm is int target && target != info.CurrentRpm) Add("Target " + N(target) + " RPM", "Accent", "The speed the cooler is heading for");
        if (info.ControlTemp is int temp) Add($"Curve at {temp}°C", "TransferWarn", "The temperature the curve follows, after smoothing");
        if (info.Config?.Mode == "curve" && info.ControlSource is { } followed) Add("Curve follows " + followed, "Muted", "Choose the sensors under Sensors");
        if (info.SensorError is { } sensorError) Add(sensorError, "RiskHigh", "Check the CPU sensors under Sensors");
        if (info.Realtime == false && info.Gear != null) Add("Gear " + CoolerClient.GearName(info.Gear), "Muted");
        if (info.LightBand is int band && info.Config?.Bands is { } b && band < b.Length) Add($"Lights preset {b[band].Preset}", "Muted", $"From {b[band].MinTemp}°C");
        // S207: the cooler's ceiling on its power now, as THRM reads it from the status, when it is below 4,000 RPM.
        if (info.Connected && info.TopRpm is int top && top < 4000)
            Add($"Top {top:N0} RPM", "TransferWarn", info.Model is "BS2" or "BS3" ? "This cooler model tops out at 3,300 RPM"
                : $"On its power now the cooler reaches {top:N0} RPM; a USB-C PD charger of 27 W or more unlocks 4,000 RPM");
        if (info.Config?.LaptopFollow == true && info.Laptop is { } laptop)
        {
            string modeName = CoolerLaptopInfo.ModeName(laptop.PowerMode);
            switch (laptop.State)
            {
                case "following" when laptop.PerChip && laptop.Table is { Length: 10 } chipTable:
                    Add($"Laptop fans by temperature, levels {chipTable.Min()}–{chipTable.Max()}", "Accent",
                        "Each step of the laptop's fan table, shared by both fans, gets the cooler curve's share of its top speed at the hotter of that step's CPU and GPU temperatures (fan table " + string.Join(", ", chipTable) + ")");
                    break;
                case "following": Add("Laptop fans level " + laptop.Level + " of 10", "Accent", "The laptop's fan table follows the cooler's share of its top speed"); break;
                case "needs_custom": Add("Laptop fans need Custom mode", "TransferWarn", "The laptop is in " + modeName + " mode; its fans follow the cooler only in Custom mode (Fn+Q or Lenovo's toolkit). Pathweft never changes the power mode"); break;
                case "unsupported": Add("No Lenovo fan table", "Muted", "This PC has no Lenovo fan interface"); break;
                case "cooler_lost": Add("Laptop fans on their own curve", "TransferWarn", "The cooler is not connected, so the laptop's own fan table is back and its fans follow the temperature; they follow the cooler again when it returns"); break;
                case "waiting": Add("Laptop fans on their own curve", "Muted", "Waiting for the cooler's speed"); break;
                case "error": Add("Laptop fans: " + laptop.Error, "RiskHigh"); break;
            }
            if (laptop.OtherWriter && laptop.State == "following")
                Add("Lenovo toolkit also sets the fans", "TransferWarn", "Lenovo Legion Toolkit writes the same fan table on its own events; Pathweft puts its table back within seconds");
        }
        if (info.Config is { Mode: "curve", Learning: true, Active: { } learnedCurve })
        {
            int adjusted = learnedCurve.Offsets.Count(o => o != 0);
            string when = info.LearnedAt is { } la ? "; last change " + la.ToLocalTime().ToString("t", CultureInfo.CurrentCulture) : "";
            Add(adjusted > 0 ? $"Learned {adjusted} of {learnedCurve.Points.Length} points" : "Learning", "Accent",
                "The curve's speeds adjust when a temperature holds steady" + when);
        }
        if (info.Config?.Imported is { } at) Add("THRM settings imported " + at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), "Muted");
        if (!string.IsNullOrEmpty(info.Error)) Add(info.Error, "RiskHigh");
    }

    /// Puts the settings into the controls when they changed in the service (another window, an agent, an import);
    /// an edited, unsaved curve is kept.
    void Fill()
    {
        var cfg = info?.Config;
        foreach (UIElement child in Children) if (child != Children[0] && child != chips) child.IsEnabled = cfg != null;
        if (cfg == null) { Buttons(); return; }
        int? liveTemp = info.ControlTemp;
        chart.SetLive(cfg.Mode == "curve" && liveTemp is int t ? (t, info.CommandedRpm ?? -1) : null);
        string raw = cfg.Raw.GetRawText();
        if (raw == shownConfig) { Buttons(); return; }
        shownConfig = raw;
        filling = true;
        try
        {
            enable.IsChecked = cfg.Enabled;
            ShowMode(cfg.Mode);
            profile.Items.Clear();
            foreach (var p in cfg.Profiles) profile.Items.Add(p);
            profile.SelectedItem = cfg.Active;
            // One curve only: no picker (the owner: hide a dropdown with a single entry).
            profile.Visibility = cfg.Profiles.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (!dirty && cfg.Active is { } active) chart.Set(active.Points, cfg.Learning ? active.Offsets : null);
            learning.IsChecked = cfg.Learning;
            string[] biasIds = ["balanced", "cooling", "quiet"];
            for (int i = 0; i < biasButtons.Length; i++) biasButtons[i].Tag = biasIds[i] == cfg.LearningBias ? "on" : null;
            biasPill.Visibility = cfg.Learning ? Visibility.Visible : Visibility.Collapsed;
            targetTemp.SelectedItem = targetTemp.Items.Cast<Choice>().FirstOrDefault(c => c.Id == cfg.TargetTemp.ToString(CultureInfo.InvariantCulture));
            resetLearning.Visibility = cfg.Active?.Offsets.Any(o => o != 0) == true ? Visibility.Visible : Visibility.Collapsed;
            string[] sourceIds = ["max", "cpu", "gpu"];
            for (int i = 0; i < sourceButtons.Length; i++) sourceButtons[i].Tag = sourceIds[i] == cfg.TempSource ? "on" : null;
            int maxGear = info.GearLimit ?? (info.Tier is int tier and > 0 ? tier switch { 1 => 2, 2 => 3, _ => 4 } : 4);
            for (int i = 0; i < gearButtons.Length; i++)
            {
                gearButtons[i].Tag = CoolerClient.Gears[i] == cfg.Gear ? "on" : null;
                gearButtons[i].IsEnabled = i < maxGear;
                int levelRpm = i < cfg.GearRpm.Length ? cfg.GearRpm[i][Math.Max(0, Array.IndexOf(CoolerClient.Levels, cfg.GearLevels.GetValueOrDefault(CoolerClient.Gears[i], "medium")))] : 0;
                gearButtons[i].ToolTip = i < maxGear ? $"{CoolerClient.GearNames[i]}: {levelRpm.ToString("N0", CultureInfo.CurrentCulture)} RPM" : "This cooler cannot select this gear";
            }
            int g = Math.Max(0, Array.IndexOf(CoolerClient.Gears, cfg.Gear));
            for (int i = 0; i < levelButtons.Length; i++)
            {
                levelButtons[i].Tag = CoolerClient.Levels[i] == cfg.Level ? "on" : null;
                levelButtons[i].ToolTip = g < cfg.GearRpm.Length && i < cfg.GearRpm[g].Length ? cfg.GearRpm[g][i].ToString("N0", CultureInfo.CurrentCulture) + " RPM" : null;
            }
            speed.Value = cfg.FixedRpm;
            speedText.Text = cfg.FixedRpm.ToString("N0", CultureInfo.CurrentCulture) + " RPM";
            lights.SelectedItem = lights.Items.Cast<Choice>().FirstOrDefault(c => c.Id == cfg.Lights);
            brightness.Value = cfg.Brightness;
            bool animated = cfg.Lights is "rotation" or "flow" or "breathing";
            speedPill.Visibility = animated ? Visibility.Visible : Visibility.Collapsed;
            string[] speedIds = ["slow", "medium", "fast"];
            for (int i = 0; i < speedButtons.Length; i++) speedButtons[i].Tag = speedIds[i] == cfg.LightSpeed ? "on" : null;
            colours.Visibility = cfg.Lights is "single" or "multi" or "rotation" or "breathing" ? Visibility.Visible : Visibility.Collapsed;
            if (!colours.IsKeyboardFocusWithin) colours.Text = string.Join(" ", cfg.Colours);
            brightness.Visibility = brightnessText.Visibility = cfg.Lights == "off" ? Visibility.Collapsed : Visibility.Visible;
            bands.Children.Clear();
            if (cfg.Lights == "smart_temp")
                foreach (var (min, preset) in cfg.Bands) bands.Children.Add(PerformanceDetailBar.Chip($"From {min}°C: preset {preset}", "Muted"));
            gearLight.IsChecked = cfg.GearLight; powerOn.IsChecked = cfg.PowerOnStart; sleepOff.IsChecked = cfg.SuspendTurnOff;
            followButton.IsChecked = cfg.FollowCoolerButton;
            laptopFollow.IsChecked = cfg.LaptopFollow;
            laptopFollow.Visibility = info.Laptop?.Supported == true || cfg.LaptopFollow ? Visibility.Visible : Visibility.Collapsed;
            startStop.SelectedItem = startStop.Items.Cast<Choice>().FirstOrDefault(c => c.Id == cfg.SmartStartStop);
        }
        finally { filling = false; }
        Buttons();
    }

    void SendColours()
    {
        var list = colours.Text.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(c => c.TrimStart('#')).ToArray();
        _ = Send(new { colours = list });
    }

    Task SaveCurve() => info?.Config?.Active is { } c ? Curve(new { profile = c.Id, points = chart.Points }) : Task.CompletedTask;

    async Task Curve(object fields)
    {
        if (await Ask(() => CoolerClient.CurveAsync(fields, CancellationToken.None))) { dirty = false; shownConfig = null; }
        await RefreshAsync();
    }

    async Task Send(object fields)
    {
        if (filling) return;
        await Ask(() => CoolerClient.SetAsync(fields, CancellationToken.None));
        shownConfig = null;
        await RefreshAsync();
    }

    async Task Import()
    {
        string text;
        try { text = await System.IO.File.ReadAllTextAsync(CoolerClient.ThrmConfigPath); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Show("THRM's settings could not be read: " + ex.Message, "RiskHigh"); return; }
        if (await Ask(() => CoolerClient.ImportAsync(text, CancellationToken.None))) { dirty = false; shownConfig = null; }
        await RefreshAsync();
    }

    /// One change; its answer replaces the result chip: applied, saved for when the cooler is controlled, or the refusal.
    async Task<bool> Ask(Func<Task<CoolerAnswer>> request)
    {
        try
        {
            var answer = await request();
            if (answer == null) { Show(HardwareClient.Shared.LastError ?? "The hardware service is not running", "RiskHigh"); return false; }
            Show(answer.Outcome == "applied" ? "Applied" : "Saved; it applies while Pathweft controls a connected cooler", answer.Outcome == "applied" ? "NetworkAllowed" : "Muted");
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.IO.IOException)
        {
            Show(ex.Message, "RiskHigh");
            return false;
        }
    }

    void Show(string text, string tone)
    {
        result.Children.Clear();
        result.Children.Add(PerformanceDetailBar.Chip(text, tone));
    }

#if DEBUG
    internal CheckBox LaptopFollowForVerification => laptopFollow;
    internal CheckBox LearningForVerification => learning;
    internal string TargetForVerification => (targetTemp.SelectedItem as Choice)?.Id;
    internal async Task SensorsForVerificationAsync() { sensorsPanel.Visibility = Visibility.Visible; sensorShape = null; await RefreshAsync(); }
    internal string[] CpuSensorRowsForVerification => cpuChecks.Keys.ToArray();
    internal string[] GpuCardsForVerification => gpuCard.Items.Cast<Choice>().Select(c => c.Id).ToArray();
    internal bool ForgetLearnedShownForVerification => resetLearning.Visibility == Visibility.Visible;
    internal CoolerInfo InfoForVerification => info;
    internal Task DeviceForVerificationAsync(bool refresh) { devicePanel.Visibility = Visibility.Visible; return LoadDeviceAsync(refresh); }
    internal string[] DeviceRowsForVerification => deviceRows;
    internal bool DeviceButtonShownForVerification => deviceInfo.Visibility == Visibility.Visible;
    internal Button ImportButtonForVerification => import;
    internal string ConnectionButtonForVerification => connection.Visibility == Visibility.Visible ? (string)connection.Content : null;
    internal bool FollowButtonShownForVerification => followButton.IsVisible;
    internal string BrightnessTextForVerification => brightnessText.Visibility == Visibility.Visible ? brightnessText.Text : null;
    internal string[] ChipsForVerification => chips.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text).ToArray();
    internal string ResultForVerification => result.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text).FirstOrDefault();
    internal CoolerCurveChart ChartForVerification => chart;
    internal string ModeForVerification => mode;
    internal bool ProfilePickerShownForVerification => profile.Visibility == Visibility.Visible;
    internal bool[] GearsEnabledForVerification => gearButtons.Select(b => b.IsEnabled).ToArray();
    internal Task SaveCurveForVerification() => SaveCurve();
    internal Task ModeForVerificationAsync(string id) { ShowMode(id); return Send(new { mode = id }); }
    internal Task GearForVerificationAsync(string gear) => Send(new { gear });
    internal Task ImportForVerification() => Import();
#endif
}
