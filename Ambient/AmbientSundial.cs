// AMB-27 (docs/AMBILIGHT.md): a day as a ring: day, night and the changes between them, and where the time is now. After
// OfficeSundial.h of https://github.com/Darkaxt/OpenRGB-Ambient at 2fb7f47, which is after https://github.com/Tyrrrz/LightBulb.
using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FileExplorer.Ambient;

internal sealed class AmbientSundial : FrameworkElement
{
    const double Day = 86400, Thick = 12;
    static readonly Typeface Large = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Typeface Small = new("Segoe UI Variable Text, Segoe UI");
    static readonly DependencyProperty SecondsProperty = DependencyProperty.Register("Seconds", typeof(double), typeof(AmbientSundial), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    (double RiseFrom, double RiseTo, double SetFrom, double SetTo) times = (21600, 25200, 64800, 68400);
    double target;
    string said = "", tone = "";
    bool managed;

    internal AmbientSundial()
    {
        Width = Height = 210;
        AutomationProperties.SetName(this, "The day");
    }

    double Seconds { get => (double)GetValue(SecondsProperty); set => SetValue(SecondsProperty, value); }

    internal string SaysForChecks => $"{tone}; {said}";
    internal double TimeForChecks => target;

    static double Wrap(double v) => ((v % Day) + Day) % Day;

    /// `root`: the engine's answer about the warm screen.
    internal void Show(JsonNode root)
    {
        var cycle = root.At("cycle_times");
        times = (cycle.Number("sunrise_start", 21600), cycle.Number("sunrise_end", 25200), cycle.Number("sunset_start", 64800), cycle.Number("sunset_end", 68400));
        managed = root.Yes("managed");
        double before = target, next = Wrap(root.Number("cycle_seconds", 0));
        target = next;
        tone = string.Create(CultureInfo.CurrentCulture, $"{root.Number("temperature", 6600):0} K, {root.Number("brightness", 1) * 100:0}%");
        said = root.Text("cycle_state") switch { "day" => "Day", "night" => "Night", "transition" => "Changing", "paused" => "Paused", _ => "Not used" };
        double step = Wrap(next - before);
        // a preview runs smoothly from answer to answer; everything else jumps to its time
        if (root.Yes("preview") && step < 7200 && IsVisible && SystemParameters.ClientAreaAnimation)
        {
            double from = Wrap(Seconds);
            BeginAnimation(SecondsProperty, new DoubleAnimation(from, from + Wrap(next - from), TimeSpan.FromMilliseconds(1000)));
        }
        else { BeginAnimation(SecondsProperty, null); Seconds = next; }
        AutomationProperties.SetHelpText(this, $"{said}, {tone}, {Clock(next)}");
        InvalidateVisual();
    }

    static string Clock(double seconds) => (DateTime.Today + TimeSpan.FromSeconds(Wrap(seconds))).ToString("t", CultureInfo.CurrentCulture);

    Brush Look(string key, Color otherwise) => TryFindResource(key) as Brush ?? new SolidColorBrush(otherwise);

    /// Midnight is below, noon above, and the time runs to the right as the sun does.
    static Point On(Point middle, double radius, double seconds)
    {
        double turn = Wrap(seconds) / Day * 2 * Math.PI;
        return new(middle.X - Math.Sin(turn) * radius, middle.Y + Math.Cos(turn) * radius);
    }

    static void Arc(DrawingContext dc, Point middle, double radius, double from, double to, Brush brush)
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
        dc.DrawGeometry(null, new Pen(brush, Thick), shape);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var middle = new Point(ActualWidth / 2, ActualHeight / 2);
        double radius = Math.Max(1, Math.Min(ActualWidth, ActualHeight) / 2 - Thick);
        dc.PushOpacity(managed ? 1 : 0.4);
        var night = Look("Palette.26FFFFFF", Color.FromArgb(0x26, 255, 255, 255));
        var day = Look("Accent", Colors.SteelBlue);
        var change = Look("AccentEdge", Color.FromArgb(0x80, 70, 130, 180));
        Arc(dc, middle, radius, times.SetTo, times.RiseFrom, night);
        Arc(dc, middle, radius, times.RiseTo, times.SetFrom, day);
        Arc(dc, middle, radius, times.RiseFrom, times.RiseTo, change);
        Arc(dc, middle, radius, times.SetFrom, times.SetTo, change);
        dc.DrawEllipse(Look("Palette.E8EEF6", Colors.White), new Pen(Look("CardBackground", Color.FromRgb(0x23, 0x29, 0x36)), 2), On(middle, radius, Seconds), 8, 8);
        dc.Pop();

        void Line(string text, double size, Typeface face, Brush brush, double y)
        {
            var words = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(words, new(middle.X - words.Width / 2, y));
        }
        var ink = Look("Palette.E8EEF6", Colors.White);
        var muted = Look("Muted", Colors.Gray);
        Line(Clock(Seconds), 24, Large, ink, middle.Y - 34);
        Line(said, 12, Small, muted, middle.Y);
        if (managed) Line(tone, 12, Small, muted, middle.Y + 18);
    }
}
