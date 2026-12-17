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
// THERM-34 (owner, 2026-12-16: the tab looked cluttered): the tab keeps the switch, the mode, Disconnect, the state and the
// curve, gear or speed, with Cooler settings at the right; the lights, the cooler options, Sensors, Schedules, Share curves,
// Device information and Import THRM settings are the same view in its settings layout in Settings, Thermals, Cooler.
internal sealed class CoolingView : Grid
{
    readonly bool settingsPage;
    readonly Button settingsLink = new() { Content = "Cooler settings", Margin = new(8, 0, 0, 6), VerticalAlignment = VerticalAlignment.Top };
    readonly StackPanel lower = new() { Margin = new(0, 10, 0, 0) };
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
        newCurve = new() { Content = "New curve", Margin = new(0, 0, 8, 6) }, deleteCurve = new() { Content = "Delete curve", Margin = new(0, 0, 8, 6) },
        // THERM-44 (THRM's curve profiles): rename and reset to the default curve.
        renameCurve = new() { Content = "Rename", Margin = new(0, 0, 8, 6) }, resetCurve = new() { Content = "Reset curve", Margin = new(0, 0, 8, 6) };
    // THERM-44: the learned adjustments as numbers, one chip per adjusted point.
    readonly WrapPanel learnedChips = new() { VerticalAlignment = VerticalAlignment.Center };
    // THERM-44 (THRM's gear RPM editor): each gear's three speeds, saved together; Reset speeds puts the defaults back.
    readonly TextBox[][] gearSpeeds = Enumerable.Range(0, 4).Select(_ => Enumerable.Range(0, 3).Select(_ => new TextBox { Width = 70, Margin = new(0, 0, 8, 4), VerticalContentAlignment = VerticalAlignment.Center }).ToArray()).ToArray();
    readonly Button editSpeeds = new() { Content = "Gear speeds", Margin = new(0, 8, 8, 6) }, saveSpeeds = new() { Content = "Save speeds", Margin = new(0, 4, 8, 6) },
        resetSpeeds = new() { Content = "Reset speeds", Margin = new(0, 4, 8, 6) };
    readonly StackPanel speedsPanel = new() { Visibility = Visibility.Collapsed };
    // Audit issue 136: cells typed in keep their text through status refreshes until the speeds are saved or reset.
    readonly bool[][] speedEdited = Enumerable.Range(0, 4).Select(_ => new bool[3]).ToArray();
    // Verification: the dialogs' answers without showing them (a check never opens a blocking dialog).
    internal Func<string, string, string> AskForVerification;
    internal Func<string, string[], int> ChooseForVerification;
    CoolerCurveInfo shownProfile;
    readonly Grid curvePanel = new();
    // THERM-26/40: learning from steady temperatures and its running state.
    readonly CheckBox learning = new() { Content = "Learn from the temperatures", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 6) };
    readonly TextBlock learningStatus = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 6), Visibility = Visibility.Collapsed };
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
    // THERM-32: the Schedules panel (THRM's time-based curves), the Share panel (curve share codes) and the Flydigi Space
    // Station compatibility setting among the device options.
    readonly Button schedulesButton = new() { Content = "Schedules", Margin = new(0, 2, 8, 6), HorizontalAlignment = HorizontalAlignment.Left },
        shareButton = new() { Content = "Share curves", Margin = new(0, 2, 8, 6), HorizontalAlignment = HorizontalAlignment.Left };
    readonly StackPanel schedulesPanel = new() { Visibility = Visibility.Collapsed, Margin = new(0, 0, 0, 6) },
        scheduleRows = new() { Margin = new(0, 0, 0, 4) },
        sharePanel = new() { Visibility = Visibility.Collapsed, Margin = new(0, 0, 0, 6) };
    readonly CheckBox scheduleOn = new() { Content = "Switch curves on a schedule", Margin = new(0, 3, 16, 6) };
    readonly Button addRule = new() { Content = "Add period", Margin = new(0, 0, 8, 6), HorizontalAlignment = HorizontalAlignment.Left };
    readonly List<ScheduleRow> rules = [];
    Task flydigiUndoing = Task.CompletedTask;
    string scheduleShape;
    readonly TextBox shareCode = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 90, Margin = new(0, 0, 8, 6), VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        pasteCode = new() { TextWrapping = TextWrapping.Wrap, MaxHeight = 90, MinWidth = 320, Margin = new(0, 0, 8, 6), AcceptsReturn = true, MaxLength = CoolerClient.MaxShareCode, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly Button exportCode = new() { Content = "Show code", Margin = new(0, 0, 8, 6) }, copyCode = new() { Content = "Copy", Margin = new(0, 0, 8, 6), IsEnabled = false },
        importCode = new() { Content = "Import code", Margin = new(0, 0, 8, 6) };
    readonly CheckBox flydigiCompat = new() { Content = "Space Station compatibility", Margin = new(0, 3, 16, 3), Visibility = Visibility.Collapsed };
    // THERM-42 (THRM's Legion Fn+Q takeover): the laptop's power mode picks the gear; one choice per mode.
    static readonly string[] FnQModes = ["Quiet", "Balance", "Performance", "Extreme", "GodMode"];
    readonly CheckBox fnq = new() { Content = "Fn+Q picks the cooler gear", Margin = new(0, 3, 16, 3), Visibility = Visibility.Collapsed };
    readonly StackPanel fnqRows = new() { Visibility = Visibility.Collapsed, Margin = new(0, 2, 0, 4) };
    readonly Dictionary<string, ComboBox> fnqChoices = [];
    readonly TextBlock flydigiState = new() { Margin = new(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    readonly Button flydigiUndo = new() { Content = "Put the earlier rules back", Margin = new(0, 0, 8, 6), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    /// The curve an unsaved edit belongs to: a schedule may make another curve active meanwhile, and Save curve still saves
    /// the edit to the curve it was made on.
    string editedProfile;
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
    readonly ComboBox startStop = new() { DisplayMemberPath = "Name" };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) }, brightnessDelay = new() { Interval = TimeSpan.FromMilliseconds(450) };
    CoolerInfo info;
    string shownConfig;
    bool busy, filling, dirty, deviceLoading;
    // Audit issue 113: changes on their way to the service; a poll meanwhile leaves the switch as the click set it.
    int sending;
    string mode = "curve";

    internal CoolingView(bool settingsPage = false)
    {
        this.settingsPage = settingsPage;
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
            b.Click += (_, _) => _ = PickMode(m.Id);
            return b;
        }).ToArray();
        var pill = PerformancePanel.NetworkPill(modeButtons); pill.Margin = new(0, 0, 12, 6); pill.HorizontalAlignment = HorizontalAlignment.Left;
        bar.Children.Add(pill);
        import.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(import, "Import THRM settings");
        import.ToolTip = "Reads THRM's settings (curves, learned adjustments, gears, lights, options) and keeps the on or off state";
        import.Click += (_, _) => _ = Import();
        connection.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(connection, "Connect or disconnect the cooler");
        connection.Click += (_, _) => _ = Send(new { connection = info?.State == "connected" ? "disconnect" : "connect" });
        if (settingsPage)
        {
            // THERM-34: Settings, Thermals, Cooler starts with the switch and Import THRM settings. Audit issue 115: both stay
            // off until the hardware service answers with the settings (Fill).
            var top = new WrapPanel();
            import.Margin = new(0, 0, 0, 6);
            enable.IsEnabled = import.IsEnabled = false;
            bar.Children.Remove(enable); top.Children.Add(enable); top.Children.Add(import);
            Children.Add(top);
        }
        else
        {
            // The switch and the mode at the left, Disconnect and Cooler settings at the right (THERM-34; Import THRM
            // settings had this place, owner, 2026-12-15, and moved to the settings with the other options).
            var top = new DockPanel();
            settingsLink.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(settingsLink, "Cooler settings");
            settingsLink.ToolTip = "The lights, the cooler options, Sensors, Schedules, Share curves, Device information and Import THRM settings, in Settings → Thermals → Cooler";
            settingsLink.Click += (_, _) => (Window.GetWindow(this) as MainWindow)?.OpenCoolerSettings();
            DockPanel.SetDock(settingsLink, Dock.Right); DockPanel.SetDock(connection, Dock.Right);
            top.Children.Add(settingsLink); top.Children.Add(connection); top.Children.Add(bar);
            Children.Add(top);
        }
        AutomationProperties.SetName(chips, "Cooler state"); SetRow(chips, 1); Children.Add(chips);
        AutomationProperties.SetName(result, "Cooler change result"); SetRow(result, 2); Children.Add(result);

        // Curve panel: its toolbar, then the editor.
        curvePanel.RowDefinitions.Add(new() { Height = GridLength.Auto }); curvePanel.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var tools = new WrapPanel();
        profile.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(profile, "Fan curve"); profile.ToolTip = "The active fan curve";
        profile.SelectionChanged += (_, _) => { if (!filling && profile.SelectedItem is CoolerCurveInfo c) _ = SwitchCurve(c); };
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
        foreach (var b in new[] { save, revert, newCurve, renameCurve, resetCurve, deleteCurve }) { b.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(b, (string)b.Content); tools.Children.Add(b); }
        renameCurve.ToolTip = "Gives this curve another name"; resetCurve.ToolTip = "Puts the default curve's points in this curve";
        save.ToolTip = "Sends the edited curve to the cooler"; revert.ToolTip = "Back to the saved curve";
        newCurve.ToolTip = "A copy of this curve as a new one"; deleteCurve.ToolTip = "Removes this curve";
        save.Click += (_, _) => _ = SaveCurve();
        revert.Click += (_, _) => { dirty = false; editedProfile = null; shownConfig = null; Fill(); };
        newCurve.Click += (_, _) => _ = NewCurve();
        renameCurve.Click += (_, _) => _ = RenameCurve();
        resetCurve.Click += (_, _) => _ = ResetCurve();
        deleteCurve.Click += (_, _) => _ = DeleteCurve();
        // THERM-26: learning (THRM's smart control): the switch, the bias and Forget learned, in the curve's toolbar.
        AutomationProperties.SetName(learning, "Learn from the temperatures");
        learning.ToolTip = "When a temperature holds steady, Pathweft nudges that curve point's speed: up when it is above the target temperature, down when it is well below. The learned curve shows dashed";
        learning.Click += (_, _) => _ = Send(new { learning = learning.IsChecked == true });
        tools.Children.Add(learning);
        learningStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        tools.Children.Add(learningStatus);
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
        AutomationProperties.SetName(learnedChips, "Learned adjustments");
        learnedChips.ToolTip = "What learning added to (or took from) each point's speed";
        tools.Children.Add(learnedChips);
        curvePanel.Children.Add(tools);
        chart.ToolTip = "Drag a point to change it; double-click to add one; right-click a point to remove it";
        chart.Changed += () => { if (!dirty) editedProfile = info?.Config?.ActiveProfile; dirty = true; Buttons(); };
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
        editSpeeds.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(editSpeeds, "Gear speeds");
        editSpeeds.ToolTip = "The speed of each gear's Low, Medium and High levels";
        editSpeeds.Click += (_, _) => speedsPanel.Visibility = speedsPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        editSpeeds.HorizontalAlignment = HorizontalAlignment.Left;
        gearPanel.Children.Add(editSpeeds);
        var speedGrid = new Grid();
        speedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        for (int c = 0; c < 3; c++) speedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int r = 0; r <= 4; r++) speedGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int c = 0; c < 3; c++)
        {
            var head = new TextBlock { Text = CoolerClient.LevelName(CoolerClient.Levels[c]), Margin = new(0, 0, 8, 2) };
            head.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            Grid.SetColumn(head, c + 1); speedGrid.Children.Add(head);
        }
        for (int r = 0; r < 4; r++)
        {
            var name = new TextBlock { Text = CoolerClient.GearNames[r], VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(name, r + 1); speedGrid.Children.Add(name);
            for (int c = 0; c < 3; c++)
            {
                var box = gearSpeeds[r][c];
                int gr = r, lv = c;
                box.TextChanged += (_, _) => { if (!filling) speedEdited[gr][lv] = true; };
                AutomationProperties.SetName(box, $"{CoolerClient.GearNames[r]} {CoolerClient.LevelName(CoolerClient.Levels[c])} RPM");
                box.ToolTip = "RPM, 800 to 5,000; each speed at least the one before it";
                Grid.SetRow(box, r + 1); Grid.SetColumn(box, c + 1); speedGrid.Children.Add(box);
            }
        }
        speedsPanel.Children.Add(speedGrid);
        var speedActions = new WrapPanel();
        foreach (var b in new[] { saveSpeeds, resetSpeeds }) { b.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(b, (string)b.Content); speedActions.Children.Add(b); }
        saveSpeeds.ToolTip = "Sends these speeds to the cooler (it rounds each one up so no level is slower than the one before)";
        resetSpeeds.ToolTip = "Puts the default speeds back";
        saveSpeeds.Click += (_, _) => _ = SaveSpeeds();
        resetSpeeds.Click += (_, _) => _ = ResetSpeeds();
        speedsPanel.Children.Add(speedActions);
        gearPanel.Children.Add(speedsPanel);

        // Fixed panel: the speed slider and Set speed.
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        AutomationProperties.SetName(speed, "Fixed fan speed");
        speed.ValueChanged += (_, _) => speedText.Text = ((int)speed.Value).ToString("N0", CultureInfo.CurrentCulture) + " RPM";
        setSpeed.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(setSpeed, "Set speed");
        setSpeed.Click += (_, _) => _ = Send(new { rpm = (int)speed.Value });
        speedText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        row.Children.Add(speed); row.Children.Add(speedText); row.Children.Add(setSpeed);
        fixedPanel.Children.Add(row);
        if (!settingsPage) { SetRow(body, 3); Children.Add(body); }

        // Row 4: lights and the device options (THERM-34: the settings layout only).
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
        lower.Children.Add(Label("Cooler options"));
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
        // THERM-32 (THRM flydigicompat; off by default as THRM's default).
        flydigiCompat.ToolTip = "Gives the cooler's device entries THRM's access rule, so Flydigi Space Station, which runs as a service, can no longer open the cooler while Pathweft drives it. Turning it off puts the entries' earlier rule back. Takes effect after the cooler is plugged in again";
        flydigiCompat.Click += (_, _) => _ = Send(new { flydigi_compat = flydigiCompat.IsChecked == true });
        fnq.ToolTip = "When you change the laptop's power mode with Fn+Q, the cooler turns to the gear chosen for that mode below (automatic control turns off, as when you pick a gear). Pathweft only reads the power mode";
        fnq.Click += (_, _) => { bool on = fnq.IsChecked == true; _ = Send(new { fnq = new { enabled = on, take_over = on } }); };
        foreach (var b in new[] { gearLight, powerOn, sleepOff, followButton, laptopFollow, flydigiCompat, fnq }) { AutomationProperties.SetName(b, (string)b.Content); device.Children.Add(b); }
        foreach (var mode in FnQModes)
        {
            var fnqRow = new Grid { Margin = new(0, 2, 0, 2) };
            fnqRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fnqRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            string label = mode == "GodMode" ? "Custom power mode" : mode == "Balance" ? "Balanced power mode" : mode + " power mode";
            fnqRow.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) });
            var combo = new ComboBox { DisplayMemberPath = "Name" };
            combo.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(combo, label);
            foreach (var g in CoolerClient.Gears)
                foreach (var l in CoolerClient.Levels)
                    combo.Items.Add(new Choice(g + "/" + l, char.ToUpperInvariant(g[0]) + g[1..] + ", " + l));
            string m = mode;
            combo.SelectionChanged += (_, _) =>
            {
                if (filling || combo.SelectedItem is not Choice c) return;
                var parts = c.Id.Split('/');
                _ = Send(new { fnq = new { mapping = new Dictionary<string, object> { [m] = new { gear = parts[0], level = parts[1] } } } });
            };
            Grid.SetColumn(combo, 1);
            fnqRow.Children.Add(combo);
            fnqChoices[mode] = combo;
            fnqRows.Children.Add(fnqRow);
        }
        // Owner 2026-12-17: a labelled row with Off, At once and Delayed, like the other settings' choices (THRM: "Choose
        // when cooling stops after the system shuts down").
        startStop.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(startStop, "Smart start/stop");
        foreach (var (id, name) in new[] { ("off", "Off"), ("immediate", "At once"), ("delayed", "Delayed") }) startStop.Items.Add(new Choice(id, name));
        startStop.SelectionChanged += (_, _) => { if (!filling && startStop.SelectedItem is Choice c) _ = Send(new { smart_start_stop = c.Id }); };
        lower.Children.Add(device);
        lower.Children.Add(fnqRows);
        var startStopRow = new Grid { Margin = new(0, 6, 0, 4), ToolTip = "The cooler's own setting: when it stops after the PC shuts down. Off keeps it running; Delayed waits before it stops." };
        startStopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        startStopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        startStopRow.Children.Add(new TextBlock { Text = "Smart start/stop", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) });
        Grid.SetColumn(startStop, 1);
        startStopRow.Children.Add(startStop);
        lower.Children.Add(startStopRow);
        flydigiState.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        AutomationProperties.SetName(flydigiState, "Space Station compatibility state");
        lower.Children.Add(flydigiState);
        flydigiUndo.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(flydigiUndo, "Put the earlier rules back");
        flydigiUndo.ToolTip = "The setting is off but some device entries still carry the access rule (an entry that could not be changed, or THRM set it); this puts their earlier rule back";
        flydigiUndo.Click += (_, _) => flydigiUndoing = Send(new { flydigi_compat = false });
        lower.Children.Add(flydigiUndo);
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
        schedulesButton.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(schedulesButton, "Schedules");
        schedulesButton.ToolTip = "Makes a curve active on chosen days and hours";
        schedulesButton.Click += (_, _) => { schedulesPanel.Visibility = schedulesPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; scheduleShape = null; FillSchedule(); };
        deviceButtons.Children.Add(schedulesButton);
        shareButton.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(shareButton, "Share curves");
        shareButton.ToolTip = "Every saved curve as a code to paste elsewhere, and imports a pasted code (THRM's codes too)";
        shareButton.Click += (_, _) => sharePanel.Visibility = sharePanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        deviceButtons.Children.Add(shareButton);
        lower.Children.Add(deviceButtons);
        lower.Children.Add(devicePanel);
        BuildSensors();
        lower.Children.Add(sensorsPanel);
        BuildSchedule();
        lower.Children.Add(schedulesPanel);
        BuildShare();
        lower.Children.Add(sharePanel);
        if (settingsPage) { SetRow(lower, 4); lower.IsEnabled = false; Children.Add(lower); }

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

    /// One schedule rule's controls; the rule's id stays so the service keeps it.
    sealed record ScheduleRow(string Id, CheckBox On, TextBox Name, CheckBox[] Days, TextBox Start, TextBox End, ComboBox Curve);
    static readonly string[] DayNames = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    /// THERM-32: the schedule's switch, one row per period (on, name, days, start, end, curve, Remove) and Add period.
    void BuildSchedule()
    {
        schedulesPanel.Children.Add(Label("Schedules"));
        AutomationProperties.SetName(scheduleOn, "Switch curves on a schedule");
        scheduleOn.ToolTip = "While a period matches the day and time, its curve becomes the active one (the first matching period wins); outside every period the active curve stays as it is";
        scheduleOn.Click += (_, _) => SendSchedule();
        schedulesPanel.Children.Add(scheduleOn);
        schedulesPanel.Children.Add(scheduleRows);
        addRule.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(addRule, "Add period");
        addRule.ToolTip = "A new period, every day from 22:00 to 07:00, with the active curve";
        addRule.Click += (_, _) =>
        {
            var current = Collect();
            SendSchedule(current with { Rules = [.. current.Rules, new CoolerScheduleRule(null, "", true, [0, 1, 2, 3, 4, 5, 6], "22:00", "07:00", info?.Config?.ActiveProfile)] });
        };
        schedulesPanel.Children.Add(addRule);
    }

    /// Rebuilds the period rows when the schedule or the curves changed in the service, unless one of them is being edited.
    void FillSchedule()
    {
        var cfg = info?.Config;
        if (cfg == null || schedulesPanel.Visibility != Visibility.Visible || schedulesPanel.IsKeyboardFocusWithin && scheduleShape != null) return;
        var schedule = cfg.Schedule;
        string shape = System.Text.Json.JsonSerializer.Serialize(schedule.Request()) + "#" + string.Join("|", cfg.Profiles.Select(p => p.Id + "=" + p.Name));
        if (shape == scheduleShape) return;
        scheduleShape = shape;
        filling = true;
        try
        {
            scheduleOn.IsChecked = schedule.Enabled;
            scheduleRows.Children.Clear();
            rules.Clear();
            foreach (var rule in schedule.Rules)
            {
                var line = new WrapPanel { Margin = new(0, 0, 0, 2) };
                var on = new CheckBox { IsChecked = rule.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 6), ToolTip = "This period is on" };
                AutomationProperties.SetName(on, rule.Name + " on");
                on.Click += (_, _) => SendSchedule();
                line.Children.Add(on);
                var name = new TextBox { Text = rule.Name, Width = 120, Margin = new(0, 0, 8, 6), VerticalAlignment = VerticalAlignment.Center, MaxLength = 32 };
                AutomationProperties.SetName(name, "Period name");
                line.Children.Add(name);
                var days = DayNames.Select((d, i) =>
                {
                    var box = new CheckBox { Content = d, IsChecked = rule.Weekdays.Contains(i), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 6, 6) };
                    AutomationProperties.SetName(box, rule.Name + " " + d);
                    box.Click += (_, _) => SendSchedule();
                    line.Children.Add(box);
                    return box;
                }).ToArray();
                TextBox Time(string text, string what)
                {
                    var box = new TextBox { Text = text, Width = 52, Margin = new(4, 0, 4, 6), VerticalAlignment = VerticalAlignment.Center, MaxLength = 5, ToolTip = what + " (HH:mm)" };
                    AutomationProperties.SetName(box, rule.Name + " " + what.ToLowerInvariant());
                    return box;
                }
                var start = Time(rule.Start, "Start"); var end = Time(rule.End, "End");
                line.Children.Add(start);
                var dash = new TextBlock { Text = "–", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 0, 6) };
                dash.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
                line.Children.Add(dash);
                line.Children.Add(end);
                var curve = new ComboBox { MinWidth = 130, Margin = new(4, 0, 8, 6), DisplayMemberPath = "Name" };
                curve.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(curve, rule.Name + " curve");
                foreach (var p in cfg.Profiles) curve.Items.Add(new Choice(p.Id, p.Name));
                curve.SelectedItem = curve.Items.Cast<Choice>().FirstOrDefault(c => c.Id == rule.Profile);
                curve.SelectionChanged += (_, _) => SendSchedule();
                line.Children.Add(curve);
                var remove = new Button { Content = "Remove", Margin = new(0, 0, 8, 6), VerticalAlignment = VerticalAlignment.Center };
                remove.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(remove, "Remove " + rule.Name);
                string id = rule.Id;
                remove.Click += (_, _) => { var current = Collect(); SendSchedule(current with { Rules = current.Rules.Where(x => x.Id != id).ToArray() }); };
                line.Children.Add(remove);
                foreach (var box in new[] { name, start, end })
                {
                    box.LostKeyboardFocus += (_, _) => SendSchedule();
                    box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; SendSchedule(); } };
                }
                rules.Add(new ScheduleRow(rule.Id, on, name, days, start, end, curve));
                scheduleRows.Children.Add(line);
            }
        }
        finally { filling = false; }
    }

    /// The schedule as the rows show it now.
    CoolerScheduleInfo Collect() => new(scheduleOn.IsChecked == true, rules.Select(x => new CoolerScheduleRule(
        x.Id, x.Name.Text.Trim(), x.On.IsChecked == true, x.Days.Select((d, i) => d.IsChecked == true ? i : -1).Where(i => i >= 0).ToArray(),
        x.Start.Text.Trim(), x.End.Text.Trim(), (x.Curve.SelectedItem as Choice)?.Id)).ToArray());

    /// Sends the schedule when it differs from the saved one; the service normalizes it as THRM does and the rows show the result.
    void SendSchedule(CoolerScheduleInfo schedule = null)
    {
        if (filling || info?.Config == null) return;
        schedule ??= Collect();
        if (System.Text.Json.JsonSerializer.Serialize(schedule.Request()) == System.Text.Json.JsonSerializer.Serialize(info.Config.Schedule.Request())) return;
        scheduleShape = null;
        _ = Send(new { schedule = schedule.Request() });
    }

    /// THERM-32: Show code fills the code of every saved curve with Copy; a pasted code is imported with Import code.
    void BuildShare()
    {
        sharePanel.Children.Add(Label("Share curves"));
        var top = new WrapPanel();
        foreach (var b in new[] { exportCode, copyCode, importCode }) { b.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(b, (string)b.Content); }
        exportCode.ToolTip = "The code of every saved curve, which THRM and Pathweft import";
        exportCode.Click += async (_, _) =>
        {
            try
            {
                using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                string code = await CoolerClient.ExportCodeAsync(cancel.Token);
                if (code == null) { Show(HardwareClient.Shared.LastError ?? "The hardware service is not running", "RiskHigh"); return; }
                shareCode.Text = code;
                copyCode.IsEnabled = true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.IO.IOException) { Show(ex.Message, "RiskHigh"); }
        };
        copyCode.ToolTip = "Copies the code to the clipboard";
        copyCode.Click += (_, _) =>
        {
            try { Clipboard.SetText(shareCode.Text); Show("Code copied", "NetworkAllowed"); }
            catch (System.Runtime.InteropServices.ExternalException ex) { Show("The clipboard is busy: " + ex.Message, "RiskHigh"); }
        };
        top.Children.Add(exportCode); top.Children.Add(copyCode);
        sharePanel.Children.Add(top);
        AutomationProperties.SetName(shareCode, "Share code");
        sharePanel.Children.Add(shareCode);
        var bottom = new WrapPanel();
        AutomationProperties.SetName(pasteCode, "Code to import"); pasteCode.ToolTip = "Paste a code that starts with B2C1.";
        // A pasted code keeps every line (audit issue 95: the service ignores the line breaks); Enter typed imports.
        pasteCode.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; _ = ImportShared(); } };
        importCode.ToolTip = "Adds the code's curves (under new names when taken) and makes its active curve active";
        importCode.Click += (_, _) => _ = ImportShared();
        bottom.Children.Add(pasteCode); bottom.Children.Add(importCode);
        sharePanel.Children.Add(bottom);
    }

    async Task ImportShared()
    {
        string code = pasteCode.Text;
        if (await Ask(() => CoolerClient.ImportCodeAsync(code, CancellationToken.None))) { dirty = false; editedProfile = null; shownConfig = null; pasteCode.Clear(); shareCode.Clear(); copyCode.IsEnabled = false; }
        await RefreshAsync();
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
        renameCurve.IsEnabled = resetCurve.IsEnabled = cfg?.Active != null;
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
            FillSchedule();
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
        // THERM-34: the tab shows the curve's chips, the settings the lights, laptop fan and import chips; both show the
        // cooler's state and model (audit issue 113: the settings' switch has its state beside it).
        void Add(string text, string tone, string tip = null, bool setting = false, bool both = false)
        {
            if (!both && setting != settingsPage) return;
            var chip = PerformanceDetailBar.Chip(text, tone); if (tip != null) chip.ToolTip = tip; chips.Children.Add(chip);
        }
        void Setting(string text, string tone, string tip = null) => Add(text, tone, tip, setting: true);
        connection.Visibility = info is { Enabled: true, State: "connected" or "disconnected" or "no_device" } ? Visibility.Visible : Visibility.Collapsed;
        deviceInfo.Visibility = info?.State == "connected" ? Visibility.Visible : Visibility.Collapsed;
        if (info?.State != "connected") devicePanel.Visibility = Visibility.Collapsed;
        connection.Content = info?.State == "connected" ? "Disconnect" : "Connect";
        connection.ToolTip = info?.State == "connected" ? "Closes the cooler and leaves it as it is; Pathweft does not reconnect until you press Connect"
            : "Connects to the cooler now; if it fails, the reason shows below";
        if (info == null) { flydigiCompat.Visibility = flydigiState.Visibility = flydigiUndo.Visibility = Visibility.Collapsed; Add("Hardware service not running", "RiskHigh", HardwareClient.Shared.LastError, both: true); return; }
        string tone = info.State switch { "connected" => "NetworkAllowed", "thrm_running" or "no_device" => "TransferWarn", _ => "Muted" };
        Add(CoolerClient.StateText(info.State), tone, info.State == "thrm_running" ? "Close THRM: two programs must never drive the cooler at once" : null, both: true);
        if (info.Model != null) Add(info.Model, "Muted", info.Firmware != null ? "Firmware " + info.Firmware : null, both: true);
        string N(int v) => v.ToString("N0", CultureInfo.CurrentCulture);
        if (info.CurrentRpm is int rpm) Add("Fan " + N(rpm) + " RPM", "Accent");
        if (info.TargetRpm is int target && target != info.CurrentRpm) Add("Target " + N(target) + " RPM", "Accent", "The speed the cooler is heading for");
        if (info.ControlTemp is int temp) Add($"Curve at {temp}°C", "TransferWarn", "The temperature the curve follows, after smoothing");
        if (info.Config?.Mode == "curve" && info.ControlSource is { } followed) Add("Curve follows " + followed, "Muted", "Choose the sensors in Settings → Thermals → Cooler, Sensors");
        if (info.SensorError is { } sensorError) Add(sensorError, "RiskHigh", "Check the CPU sensors in Settings → Thermals → Cooler, Sensors");
        if (info.Realtime == false && info.Gear != null) Add("Gear " + CoolerClient.GearName(info.Gear), "Muted");
        if (info.LightBand is int band && info.Config?.Bands is { } b && band < b.Length) Setting($"Lights preset {b[band].Preset}", "Muted", $"From {b[band].MinTemp}°C");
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
                    Setting($"Laptop fans by temperature, levels {chipTable.Min()}–{chipTable.Max()}", "Accent",
                        "Each step of the laptop's fan table, shared by both fans, gets the cooler curve's share of its top speed at the hotter of that step's CPU and GPU temperatures (fan table " + string.Join(", ", chipTable) + ")");
                    break;
                case "following": Setting("Laptop fans level " + laptop.Level + " of 10", "Accent", "The laptop's fan table follows the cooler's share of its top speed"); break;
                case "needs_custom": Setting("Laptop fans need Custom mode", "TransferWarn", "The laptop is in " + modeName + " mode; its fans follow the cooler only in Custom mode (Fn+Q or Lenovo's toolkit). Pathweft never changes the power mode"); break;
                case "unsupported": Setting("No Lenovo fan table", "Muted", "This PC has no Lenovo fan interface"); break;
                case "cooler_lost": Setting("Laptop fans on their own curve", "TransferWarn", "The cooler is not connected, so the laptop's own fan table is back and its fans follow the temperature; they follow the cooler again when it returns"); break;
                case "waiting": Setting("Laptop fans on their own curve", "Muted", "Waiting for the cooler's speed"); break;
                case "error": Setting("Laptop fans: " + laptop.Error, "RiskHigh"); break;
            }
            if (laptop.OtherWriter && laptop.State == "following")
                Setting("Lenovo toolkit also sets the fans", "TransferWarn", "Lenovo Legion Toolkit writes the same fan table on its own events; Pathweft puts its table back within seconds");
        }
        if (info.Config is { Mode: "curve", Learning: true, Active: { } learnedCurve })
        {
            int adjusted = learnedCurve.Offsets.Count(o => o != 0);
            string when = info.LearnedAt is { } la ? "; last change " + la.ToLocalTime().ToString("t", CultureInfo.CurrentCulture) : "";
            Add(adjusted > 0 ? $"Learned {adjusted} of {learnedCurve.Points.Length} points" : "Learning", "Accent",
                "The curve's speeds adjust when a temperature holds steady" + when);
        }
        // THERM-32: an unsaved edit of a curve the schedule has since replaced as the active one.
        if (dirty && editedProfile != null && editedProfile != info.Config?.ActiveProfile && info.Config?.Profiles.FirstOrDefault(p => p.Id == editedProfile) is { } edited)
            Add("Unsaved edit of " + edited.Name, "TransferWarn", "The schedule made " + (info.Config.Active?.Name ?? "another curve") + " active; Save curve saves the edit to " + edited.Name + ", Undo changes shows the active curve");
        // THERM-32 (THRM flydigicompat): Space Station can take the cooler while the compatibility setting is off.
        if (info.Flydigi is { ServiceRunning: true } && info.Config?.FlydigiCompat != true)
            Add("Flydigi Space Station is running", "TransferWarn", "Space Station can open the cooler and fight Pathweft for it; turn on Space Station compatibility in Settings → Thermals → Cooler, or close Space Station", both: true);
        flydigiCompat.Visibility = info.Flydigi?.Supported == true ? Visibility.Visible : Visibility.Collapsed;
        flydigiState.Visibility = flydigiCompat.Visibility;
        flydigiUndo.Visibility = info.Flydigi is { Supported: true, Applied: > 0 } && info.Config?.FlydigiCompat != true ? Visibility.Visible : Visibility.Collapsed;
        flydigiState.Text = info.Flydigi is { Supported: true } fd ? "Space Station compatibility: " + fd.StateText(info.Config?.FlydigiCompat == true) : "";
        if (info.Config?.Imported is { } at) Setting("THRM settings imported " + at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), "Muted");
        if (!string.IsNullOrEmpty(info.Error)) Add(info.Error, "RiskHigh", both: true);
    }

    /// Puts the settings into the controls when they changed in the service (another window, an agent, an import);
    /// an edited, unsaved curve is kept.
    void Fill()
    {
        var cfg = info?.Config;
        foreach (UIElement child in Children) if (child != Children[0] && child != chips) child.IsEnabled = cfg != null;
        // Audit issue 115: in the settings layout the first row is the switch and Import, which need the service too.
        if (settingsPage) enable.IsEnabled = import.IsEnabled = cfg != null;
        if (cfg == null) { Buttons(); return; }
        int? liveTemp = info.ControlTemp;
        chart.SetLive(cfg.Mode == "curve" && liveTemp is int t ? (t, info.CommandedRpm ?? -1) : null);
        // THERM-40: update the learning running state on every status poll even when config is unchanged.
        string lState = cfg.Learning ? info.LearningState : null;
        learningStatus.Text = string.IsNullOrEmpty(lState) ? "" : char.ToUpperInvariant(lState[0]) + lState[1..];
        learningStatus.Visibility = string.IsNullOrEmpty(lState) ? Visibility.Collapsed : Visibility.Visible;
        string raw = cfg.Raw.GetRawText();
        if (raw == shownConfig) { Buttons(); return; }
        shownConfig = raw;
        filling = true;
        try
        {
            if (sending == 0) enable.IsChecked = cfg.Enabled;
            ShowMode(cfg.Mode);
            profile.Items.Clear();
            foreach (var p in cfg.Profiles) profile.Items.Add(p);
            // Audit issue 134: while a curve has unsaved points, the picker, the chart and the learned chips stay on that curve.
            var shown = dirty && cfg.Profiles.FirstOrDefault(p => p.Id == editedProfile) is { } draft ? draft : cfg.Active;
            profile.SelectedItem = shown;
            // One curve only: no picker (the owner: hide a dropdown with a single entry).
            profile.Visibility = cfg.Profiles.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (dirty && cfg.Profiles.All(p => p.Id != editedProfile)) { dirty = false; editedProfile = null; }
            if (!dirty && cfg.Active is { } active) chart.Set(active.Points, cfg.Learning ? active.Offsets : null);
            learning.IsChecked = cfg.Learning;
            string[] biasIds = ["balanced", "cooling", "quiet"];
            for (int i = 0; i < biasButtons.Length; i++) biasButtons[i].Tag = biasIds[i] == cfg.LearningBias ? "on" : null;
            biasPill.Visibility = cfg.Learning ? Visibility.Visible : Visibility.Collapsed;
            targetTemp.SelectedItem = targetTemp.Items.Cast<Choice>().FirstOrDefault(c => c.Id == cfg.TargetTemp.ToString(CultureInfo.InvariantCulture));
            // Forget learned clears the active curve's adjustments, so it shows only while the picker shows that curve.
            resetLearning.Visibility = shown?.Id == cfg.ActiveProfile && cfg.Active?.Offsets.Any(o => o != 0) == true ? Visibility.Visible : Visibility.Collapsed;
            shownProfile = shown;
            learnedChips.Children.Clear();
            if (cfg.Learning && shown is { } learnedCurve)
                for (int i = 0; i < learnedCurve.Points.Length && i < learnedCurve.Offsets.Length; i++)
                    if (learnedCurve.Offsets[i] != 0)
                        learnedChips.Children.Add(PerformanceDetailBar.Chip($"{learnedCurve.Points[i][0]}°C {(learnedCurve.Offsets[i] > 0 ? "+" : "−")}{Math.Abs(learnedCurve.Offsets[i]).ToString("N0", CultureInfo.CurrentCulture)} RPM",
                            learnedCurve.Offsets[i] > 0 ? "TransferWarn" : "Accent"));
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 3; c++)
                    if (!speedEdited[r][c] && !gearSpeeds[r][c].IsKeyboardFocusWithin)
                        gearSpeeds[r][c].Text = r < cfg.GearRpm.Length && c < cfg.GearRpm[r].Length ? cfg.GearRpm[r][c].ToString(CultureInfo.InvariantCulture) : "";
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
            flydigiCompat.IsChecked = cfg.FlydigiCompat;
            laptopFollow.Visibility = info.Laptop?.Supported == true || cfg.LaptopFollow ? Visibility.Visible : Visibility.Collapsed;
            fnq.IsChecked = cfg.FnQEnabled;
            fnq.Visibility = info.FnQSupported || cfg.FnQEnabled ? Visibility.Visible : Visibility.Collapsed;
            fnqRows.Visibility = cfg.FnQEnabled ? Visibility.Visible : Visibility.Collapsed;
            fnq.ToolTip = (info.FnQMode is { } now ? "Power mode now: " + (now == "GodMode" ? "Custom" : now) + ". " : "")
                + "When you change the laptop's power mode with Fn+Q, the cooler turns to the gear chosen for that mode below (automatic control turns off, as when you pick a gear). Pathweft only reads the power mode";
            foreach (var (mode, combo) in fnqChoices)
            {
                var (gear, level) = cfg.FnQTarget(mode);
                combo.SelectedItem = combo.Items.Cast<Choice>().FirstOrDefault(c => c.Id == gear + "/" + level);
            }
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

    // ------------------------------------------------------------------ THERM-44: curves and gear speeds (THRM's profile actions)

    Window Owner => Window.GetWindow(this);
    string AskName(string title, string text) => AskForVerification != null ? AskForVerification(title, text) : PromptDialog.Ask(Owner, title, "Name", text, title == "New curve" ? "Create" : "Rename", selectAll: true);
    int Choose(string question, string detail, params string[] buttons) => ChooseForVerification != null ? ChooseForVerification(question, buttons) : PromptDialog.Choose(Owner, question, detail, buttons);

    async Task NewCurve()
    {
        string name = AskName("New curve", "Curve " + ((info?.Config?.Profiles.Length ?? 0) + 1));
        if (name == null) return;
        await Curve(new { name = name.Length > 32 ? name[..32] : name, points = chart.Points, activate = true });
    }

    /// Audit issue 134: the curve the picker shows (the edited one while it has unsaved points), as stored now.
    CoolerCurveInfo ShownCurve => info?.Config?.Profiles.FirstOrDefault(p => p.Id == shownProfile?.Id) ?? info?.Config?.Active;

    async Task RenameCurve()
    {
        if (ShownCurve is not { } c) return;
        string name = AskName("Rename curve", c.Name);
        if (name == null || name == c.Name) return;
        await Curve(new { profile = c.Id, name = name.Length > 32 ? name[..32] : name }, clearsDraft: false);
    }

    async Task ResetCurve()
    {
        if (ShownCurve is not { } c) return;
        if (Choose($"Reset {c.Name} to the default curve?", "Its points become the default curve's; learned adjustments stay only for points that don't change.", "Reset", "Cancel") != 0) return;
        await Curve(new { profile = c.Id, points = CoolerClient.DefaultCurve }, clearsDraft: (editedProfile ?? c.Id) == c.Id);
    }

    async Task DeleteCurve()
    {
        if (ShownCurve is not { } c) return;
        if (Choose($"Delete the curve {c.Name}?", "Its points and learned adjustments are removed. This can't be undone.", "Delete", "Cancel") != 0) return;
        await Curve(new { profile = c.Id, delete = true }, clearsDraft: (editedProfile ?? c.Id) == c.Id);
    }

    /// THRM's unsaved-curve prompt: an edited curve is saved or discarded before another curve becomes active; Cancel stays.
    async Task SwitchCurve(CoolerCurveInfo next)
    {
        if (dirty && info?.Config?.Profiles.FirstOrDefault(p => p.Id == (editedProfile ?? info.Config.ActiveProfile)) is { } edited && edited.Id != next.Id)
        {
            int answer = Choose($"Save the changes to {edited.Name}?", "You changed this curve's points.", "Save", "Discard", "Cancel");
            if (answer is not (0 or 1))
            {
                filling = true;
                try { profile.SelectedItem = shownProfile; }
                finally { filling = false; }
                return;
            }
            // Audit issue 133: the switch happens only once the save is confirmed; otherwise the draft and its curve stay.
            if (answer == 0 && !await SaveCurve())
            {
                filling = true;
                try { profile.SelectedItem = edited; }
                finally { filling = false; }
                return;
            }
            dirty = false; editedProfile = null;
        }
        else if (!dirty || next.Id != (editedProfile ?? info?.Config?.ActiveProfile)) { dirty = false; editedProfile = null; }
        await Send(new { profile = next.Id });
    }

    /// THERM-44 (THRM customSpeedDialog): a fixed speed turns automatic control off; it is confirmed first.
    Task PickMode(string id)
    {
        if (id == "fixed" && mode != "fixed" && Choose("Run the fan at a fixed speed?",
            "Automatic temperature control turns off and the fan runs at one speed, so cooling may not be enough under load.", "Fixed speed", "Cancel") != 0) return Task.CompletedTask;
        ShowMode(id);
        return Send(new { mode = id });
    }

    async Task SaveSpeeds()
    {
        var table = new int[4][];
        for (int r = 0; r < 4; r++)
        {
            table[r] = new int[3];
            for (int c = 0; c < 3; c++)
            {
                if (ParseRpm(gearSpeeds[r][c].Text) is not int v || v is < 800 or > 5000)
                {
                    Show($"{CoolerClient.GearNames[r]} {CoolerClient.LevelName(CoolerClient.Levels[c])}: a speed from 800 to 5,000 RPM", "RiskHigh");
                    gearSpeeds[r][c].Focus();
                    return;
                }
                table[r][c] = v;
            }
        }
        var submitted = SpeedTexts();
        if (await Send(new { gear_rpm = table })) ClearSpeedEdits(submitted);
    }

    async Task ResetSpeeds()
    {
        var submitted = SpeedTexts();
        if (await Send(new { gear_rpm = CoolerClient.DefaultGearRpm })) ClearSpeedEdits(submitted);
    }

    string[][] SpeedTexts() => gearSpeeds.Select(row => row.Select(b => b.Text).ToArray()).ToArray();

    /// Audit issue 136: a cell typed in while the request was on its way keeps its text; the others show the cooler's.
    void ClearSpeedEdits(string[][] submitted)
    {
        for (int r = 0; r < speedEdited.Length; r++)
            for (int c = 0; c < speedEdited[r].Length; c++)
                if (gearSpeeds[r][c].Text == submitted[r][c]) speedEdited[r][c] = false;
        shownConfig = null;
        Fill();
    }

    /// Audit issue 135: plain digits, or one thousands group ("4,000", "4.000", "4 000"), ASCII digits without a leading
    /// zero; anything else (450.0, 1,2,00, 0.900, full-width digits) is refused.
    internal static int? ParseRpm(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text?.Trim() ?? "", @"^(?:([1-9][0-9]{0,4})|([1-9])[.,\u00A0\u202F' ]([0-9]{3}))$");
        if (!m.Success) return null;
        return int.TryParse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value + m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int v) ? v : null;
    }

    Task<bool> SaveCurve() => (editedProfile ?? info?.Config?.ActiveProfile) is { } id && info?.Config?.Profiles.Any(p => p.Id == id) == true
        ? Curve(new { profile = id, points = chart.Points }) : Task.FromResult(false);

    /// One curve change; true when the service took it. A rename (clearsDraft false) keeps unsaved points.
    async Task<bool> Curve(object fields, bool clearsDraft = true)
    {
        bool ok = await Ask(() => CoolerClient.CurveAsync(fields, CancellationToken.None));
        if (ok) { if (clearsDraft) { dirty = false; editedProfile = null; } shownConfig = null; }
        await RefreshAsync();
        return ok;
    }

    async Task<bool> Send(object fields)
    {
        if (filling) return false;
        bool ok;
        sending++;
        try { ok = await Ask(() => CoolerClient.SetAsync(fields, CancellationToken.None)); }
        finally { sending--; }
        shownConfig = null;
        await RefreshAsync();
        return ok;
    }

    async Task Import()
    {
        string text;
        try { text = await System.IO.File.ReadAllTextAsync(CoolerClient.ThrmConfigPath); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Show("THRM's settings could not be read: " + ex.Message, "RiskHigh"); return; }
        if (await Ask(() => CoolerClient.ImportAsync(text, CancellationToken.None))) { dirty = false; editedProfile = null; shownConfig = null; }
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
    internal CheckBox FnQForVerification => fnq;
    internal Task NewCurveForVerification() => NewCurve();
    internal Task RenameCurveForVerification() => RenameCurve();
    internal Task ResetCurveForVerification() => ResetCurve();
    internal Task DeleteCurveForVerification() => DeleteCurve();
    internal bool[] CurveButtonsShownForVerification => [renameCurve.IsEnabled, resetCurve.IsEnabled, deleteCurve.Visibility == Visibility.Visible];
    /// The profile picker's change, as a click on another curve does it.
    internal Task PickCurveForVerification(string name)
    {
        var next = profile.Items.Cast<CoolerCurveInfo>().First(p => p.Name == name);
        filling = true;
        try { profile.SelectedItem = next; }
        finally { filling = false; }
        return SwitchCurve(next);
    }
    internal string PickedCurveForVerification => (profile.SelectedItem as CoolerCurveInfo)?.Name;
    internal TextBox GearSpeedForVerification(int gear, int level) => gearSpeeds[gear][level];
    internal Task SaveSpeedsForVerification() => SaveSpeeds();
    internal Task ResetSpeedsForVerification() => ResetSpeeds();
    internal string PickedCurveIdForVerification => (profile.SelectedItem as CoolerCurveInfo)?.Id;
    internal string[] LearnedChipsForVerification => learnedChips.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text).ToArray();
    internal Task PickModeForVerification(string id) => PickMode(id);
    internal ComboBox FnQChoiceForVerification(string mode) => fnqChoices[mode];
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
    internal bool SettingsPageForVerification => settingsPage;
    // THERM-34: which parts each layout shows (a control outside the layout has no parent).
    internal bool ShowsCurveForVerification => body.Parent == this;
    internal bool ShowsLowerForVerification => lower.Parent == this;
    internal bool ImportShownForVerification => import.Parent != null;
    internal CheckBox EnableForVerification => enable;
    internal bool ImportEnabledForVerification => import.IsEnabled;
    internal bool LowerEnabledForVerification => lower.IsEnabled;
    internal Button SettingsLinkForVerification => settingsLink.Parent != null ? settingsLink : null;
    internal string ConnectionButtonForVerification => connection.Visibility == Visibility.Visible ? (string)connection.Content : null;
    internal bool FollowButtonShownForVerification => followButton.Visibility == Visibility.Visible;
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
    internal async Task SchedulesForVerificationAsync() { schedulesPanel.Visibility = Visibility.Visible; scheduleShape = null; await RefreshAsync(); }
    internal string[] ScheduleRowsForVerification => rules.Select(x => $"{x.Name.Text}|{string.Join(",", x.Days.Select((d, i) => d.IsChecked == true ? i : -1).Where(i => i >= 0))}|{x.Start.Text}|{x.End.Text}|{(x.Curve.SelectedItem as Choice)?.Id}|{x.On.IsChecked == true}").ToArray();
    internal bool ScheduleOnForVerification => scheduleOn.IsChecked == true;
    internal Task AddPeriodForVerificationAsync() { addRule.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); return RefreshAsync(); }
    internal Task RemovePeriodForVerificationAsync(int index)
    {
        var current = Collect();
        string id = rules[index].Id;
        SendSchedule(current with { Rules = current.Rules.Where(x => x.Id != id).ToArray() });
        return RefreshAsync();
    }
    internal Task SetPeriodTimesForVerificationAsync(int index, string start, string end) { rules[index].Start.Text = start; rules[index].End.Text = end; SendSchedule(); return RefreshAsync(); }
    /// Show code only (never Copy, which would replace the owner's clipboard).
    internal async Task<string> ShowCodeForVerificationAsync()
    {
        sharePanel.Visibility = Visibility.Visible;
        exportCode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 50 && string.IsNullOrEmpty(shareCode.Text); i++) await Task.Delay(100);
        return shareCode.Text;
    }
    internal Task ImportCodeForVerificationAsync(string code) { pasteCode.Text = code; return ImportShared(); }
    internal bool CopyEnabledForVerification => copyCode.IsEnabled;
    internal bool FlydigiSettingShownForVerification => flydigiCompat.Visibility == Visibility.Visible;
    internal string FlydigiStateForVerification => flydigiState.Text;
    internal bool FlydigiUndoShownForVerification => flydigiUndo.Visibility == Visibility.Visible;
    internal Task FlydigiUndoForVerificationAsync() { flydigiUndo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); return flydigiUndoing; }
    internal bool PasteKeepsLinesForVerification => pasteCode.AcceptsReturn && pasteCode.MaxLength == CoolerClient.MaxShareCode;
    internal void MarkCurveEditedForVerification() => chart.Move(0, chart.Points[0][0], chart.Points[0][1] + 50);
    internal bool DirtyForVerification => dirty;
    internal string EditedProfileForVerification => editedProfile;
#endif
}
