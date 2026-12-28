// AMB-27 (docs/AMBILIGHT.md): a day as a ring: day, night and the changes between them, and where the time is now. After
// OfficeSundial.h of https://github.com/Darkaxt/OpenRGB-Ambient at 2fb7f47, which is after https://github.com/Tyrrrz/LightBulb.
// AMB-42 (docs/AMBILIGHT-PARITY.md): day is a thick band, night a thin one; sunrise and sunset stand beside it at their times.
using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FileExplorer.Ambient;

internal sealed class AmbientSundial : FrameworkElement
{
    const double Day = 86400, Thick = 12, Thin = 4, Between = 8;
    static readonly Typeface Large = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Typeface Small = new("Segoe UI Variable Text, Segoe UI");
    static readonly Typeface Signs = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    static readonly DependencyProperty SecondsProperty = DependencyProperty.Register("Seconds", typeof(double), typeof(AmbientSundial), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    (double RiseFrom, double RiseTo, double SetFrom, double SetTo) times = (21600, 25200, 64800, 68400);
    double target;
    string said = "", tone = "", sign = "";
    double? rises, sets;
    bool managed;

    internal AmbientSundial()
    {
        (Width, Height) = (316, 206);
        AutomationProperties.SetName(this, "The day");
    }

    double Seconds { get => (double)GetValue(SecondsProperty); set => SetValue(SecondsProperty, value); }

    /// The time the marker stands at, and where in this element.
    internal double Marker => Wrap(Seconds);
    internal Point MarkerAt => On(new(ActualWidth / 2, ActualHeight / 2), Radius, Seconds);
    double Radius => Math.Max(1, Math.Min(ActualWidth, ActualHeight) / 2 - Thick);

    internal string SaysForChecks => $"{tone}; {said}";
    internal double TimeForChecks => target;
    internal string EdgesForChecks => $"{Clock(rises ?? 0)}; {Clock(sets ?? 0)}; {sign}";

    static double Wrap(double v) => ((v % Day) + Day) % Day;

    /// `root`: the engine's answer about the warm screen.
    internal void Show(JsonNode root)
    {
        var cycle = root.At("cycle_times");
        times = (cycle.Number("sunrise_start", 21600), cycle.Number("sunrise_end", 25200), cycle.Number("sunset_start", 64800), cycle.Number("sunset_end", 68400));
        managed = root.Yes("managed");
        double before = target, next = Wrap(root.Number("cycle_seconds", 0));
        target = next;
        tone = string.Create(CultureInfo.CurrentCulture, $"{(Math.Abs(root.Number("temperature", 6600) - 6600) < 1 ? "" : root.Number("temperature", 6600).ToString("0") + " K, ")}{root.Number("brightness", 1) * 100:0}%");
        said = root.Text("cycle_state") switch { "day" => "Day", "night" => "Night", "transition" => "Changing", "paused" => "Paused", _ => "Not used" };
        bool rising = Wrap(next - times.RiseFrom) <= Wrap(times.RiseTo - times.RiseFrom);
        // sun, moon, up, down, pause, and a cross where it is not used
        sign = said switch { "Day" => "\uE706", "Night" => "\uE708", "Changing" => rising ? "\uE74A" : "\uE74B", "Paused" => "\uE769", _ => "\uE711" };
        (rises, sets) = (At(root.Text("sunrise")), At(root.Text("sunset")));
        double step = Wrap(next - before);
        // a preview runs smoothly from answer to answer; everything else jumps to its time
        if (root.Yes("preview") && step < 7200 && IsVisible && Motion.On)
        {
            double from = Wrap(Seconds);
            BeginAnimation(SecondsProperty, new DoubleAnimation(from, from + Wrap(next - from), TimeSpan.FromMilliseconds(120))); // the page asks ten times a second then
        }
        else { BeginAnimation(SecondsProperty, null); Seconds = next; }
        AutomationProperties.SetHelpText(this, $"{said}, {tone}, {Clock(next)}" + (rises is { } up && sets is { } down ? $", sunrise {Clock(up)}, sunset {Clock(down)}" : ""));
        InvalidateVisual();
    }

    static double? At(string time) => TimeSpan.TryParse(time, CultureInfo.InvariantCulture, out var t) ? t.TotalSeconds : null;

    static string Clock(double seconds) => (DateTime.Today + TimeSpan.FromSeconds(Wrap(seconds))).ToString("t", CultureInfo.CurrentCulture);

    Brush Look(string key, Color otherwise) => TryFindResource(key) as Brush ?? new SolidColorBrush(otherwise);

    /// Midnight is below, noon above, and the time runs to the right as the sun does.
    static Point On(Point middle, double radius, double seconds)
    {
        double turn = Wrap(seconds) / Day * 2 * Math.PI;
        return new(middle.X - Math.Sin(turn) * radius, middle.Y + Math.Cos(turn) * radius);
    }

    static void Arc(DrawingContext dc, Point middle, double radius, double from, double to, Brush brush, double thick)
    {
        double span = Wrap(to - from);
        if (span < 1) return;
        var shape = new StreamGeometry();
        using (var draw = shape.Open())
        {
            draw.BeginFigure(On(middle, radius, from), false, false);
            draw.ArcTo(On(middle, radius, to), new(radius, radius), 0, span > Day / 2, SweepDirection.Clockwise, true, false);
        }
        shape.Freeze();
        dc.DrawGeometry(null, new Pen(brush, thick), shape);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var middle = new Point(ActualWidth / 2, ActualHeight / 2);
        double radius = Radius;
        dc.PushOpacity(managed ? 1 : 0.4);
        var night = Look("Muted", Colors.Gray);
        var day = Look("Accent", Colors.SteelBlue);
        var change = Look("AccentEdge", Color.FromArgb(0x80, 70, 130, 180));
        Arc(dc, middle, radius, times.SetTo, times.RiseFrom, night, Thin);
        Arc(dc, middle, radius, times.RiseTo, times.SetFrom, day, Thick);
        Arc(dc, middle, radius, times.RiseFrom, times.RiseTo, change, Between);
        Arc(dc, middle, radius, times.SetFrom, times.SetTo, change, Between);
        var mark = new Pen(Look("Muted", Colors.Gray), 1.5);
        foreach (double at in new[] { 0, Day / 2 }) dc.DrawLine(mark, On(middle, radius - Thick / 2 - 4, at), On(middle, radius + Thick / 2 + 2, at));
        dc.DrawEllipse(Look("Palette.E8EEF6", Colors.White), new Pen(Look("CardBackground", Color.FromRgb(0x23, 0x29, 0x36)), 2), On(middle, radius, Seconds), 8, 8);
        dc.Pop();

        FormattedText Text(string text, double size, Typeface face, Brush brush) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        void Line(string text, double size, Typeface face, Brush brush, double y)
        {
            var words = Text(text, size, face, brush);
            dc.DrawText(words, new(middle.X - words.Width / 2, y));
        }
        // beside the ring, inside this element whatever the season
        void Edge(string name, double? time)
        {
            if (time is not { } seconds) return;
            var at = On(middle, radius + Thick / 2 + 6, seconds);
            FormattedText label = Text(name, 11, Small, Look("Muted", Colors.Gray)), clock = Text(Clock(seconds), 12, Small, Look("Palette.E8EEF6", Colors.White));
            double wide = Math.Max(label.Width, clock.Width), y = Math.Clamp(at.Y - 15, 0, Math.Max(0, ActualHeight - 32));
            bool left = at.X < middle.X;
            double x = left ? Math.Max(0, at.X - wide) : Math.Min(ActualWidth - wide, at.X);
            dc.DrawText(label, new(left ? x + wide - label.Width : x, y));
            dc.DrawText(clock, new(left ? x + wide - clock.Width : x, y + 15));
        }
        var ink = Look("Palette.E8EEF6", Colors.White);
        var muted = Look("Muted", Colors.Gray);
        Line(Clock(Day / 2), 10, Small, muted, middle.Y - radius + Thick);
        Line(Clock(0), 10, Small, muted, middle.Y + radius - Thick - 14);
        Line(sign, 15, Signs, ink, middle.Y - 54);
        Line(Clock(Seconds), 24, Large, ink, middle.Y - 36);
        Line(said, 12, Small, muted, middle.Y - 2);
        if (managed) Line(tone, 12, Small, muted, middle.Y + 15);
        Edge("Sunrise", rises); Edge("Sunset", sets); // also while the warm screen is off: "until sunrise" goes by them
    }
}
