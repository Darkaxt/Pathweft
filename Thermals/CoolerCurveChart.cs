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
