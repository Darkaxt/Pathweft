using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer.Thermals;

// Ported from THRM frontend lib/lightProgram.ts (695dfb5); preview only, no device writes.
internal sealed class LightStripPreview : FrameworkElement
{
    const int Leds = 6;
    static readonly Color[] Spectrum = [Colors.Red, Colors.Yellow, Colors.Lime, Colors.Cyan, Colors.Blue, Colors.Magenta];
    readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly Stopwatch clock = new();
    Program program = Make("off", "medium", 100, [], 1);
    string mode = "off", speed = "medium";
    int brightness = 100, preset = 1;
    string[] palette = [];

    internal LightStripPreview()
    {
        Height = 28;
        MaxWidth = 350;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        Margin = new(0, 0, 0, 8);
        timer.Tick += (_, _) => InvalidateVisual();
        IsVisibleChanged += (_, _) => UpdateTimer();
        Loaded += (_, _) => UpdateTimer();
        Unloaded += (_, _) => { timer.Stop(); clock.Stop(); };
    }

    internal void Set(string mode, string speed, int brightness, string[] palette, int preset)
    {
        if (this.mode == mode && this.speed == speed && this.brightness == brightness && this.preset == preset && this.palette.SequenceEqual(palette)) return;
        this.mode = mode; this.speed = speed; this.brightness = brightness; this.palette = palette; this.preset = preset;
        program = Make(mode, speed, brightness, palette, preset);
        clock.Reset(); UpdateTimer(); InvalidateVisual();
    }

    void UpdateTimer()
    {
        if (IsLoaded && IsVisible && program.Frames.Length > 1) { clock.Start(); timer.Start(); }
        else { timer.Stop(); clock.Stop(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = RenderSize.Width, height = RenderSize.Height;
        if (width <= 0 || height <= 0) return;
        double gap = Math.Min(4, width / 24), ledWidth = (width - gap * (Leds - 1)) / Leds;
        for (int i = 0; i < Leds; i++)
        {
            var brush = new SolidColorBrush(program.Sample(i, clock.ElapsedMilliseconds));
            brush.Freeze();
            dc.DrawRoundedRectangle(brush, null, new Rect(i * (ledWidth + gap), 1, ledWidth, height - 2), 5, 5);
        }
    }

    internal static Color Hex(string hex) => hex != null && hex.TrimStart('#') is { Length: 6 } rgb
        && uint.TryParse(rgb, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value)
        ? Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value) : Colors.Black;

    sealed record Program(Color[][] Frames, int Ticks, int Brightness)
    {
        internal Color Sample(int led, long elapsedMs)
        {
            int frameMs = Ticks * 100;
            int time = (int)(Math.Max(0, elapsedMs) % (frameMs * Frames.Length));
            int frame = time / frameMs;
            double ratio = (time % frameMs / 10 * 10) / (double)frameMs;
            Color a = Frames[frame][led], b = Frames[(frame + 1) % Frames.Length][led];
            byte Channel(byte x, byte y) => (byte)((x + (y - x) * ratio) * Brightness / 100);
            return Color.FromRgb(Channel(a.R, b.R), Channel(a.G, b.G), Channel(a.B, b.B));
        }
    }

    static Program Make(string mode, string speed, int brightness, string[] palette, int preset)
    {
        var colours = palette.Select(Hex).ToArray();
        Color At(int i) => i < colours.Length ? colours[i] : Colors.Black;
        static Color[] Uniform(Color c) => Enumerable.Repeat(c, Leds).ToArray();
        static Color[][] Frames(int count, Func<int, int, Color> get) => Enumerable.Range(0, count)
            .Select(f => Enumerable.Range(0, Leds).Select(led => get(led, f)).ToArray()).ToArray();
        int ticks = speed switch { "fast" => 5, "slow" => 15, _ => 10 };
        brightness = Math.Clamp(brightness, 0, 100);
        if (mode == "smart_temp")
        {
            if (preset == 4) return new([Uniform(Colors.Red)], 2, 100);
            if (preset == 5)
            {
                Color w = Colors.White, m = Hex("1E1EA0"), b = Hex("000050");
                Color[][] rows = [[w, m, b], [b, w, m], [b, m, w]];
                return new(Frames(3, (led, f) => rows[led % 3][f]), 10, 100);
            }
            var (baseColour, midColour, bandTicks) = preset switch
            {
                2 => (Colors.Yellow, Hex("FFFF3F"), 6), 3 => (Colors.Red, Hex("FF3F3F"), 2), _ => (Colors.Lime, Hex("3FFF3F"), 10)
            };
            Color white = Colors.White;
            Color[][] flow = [[baseColour, midColour, white, midColour], [midColour, white, midColour, baseColour], [white, midColour, baseColour, midColour]];
            return new(Frames(4, (led, f) => flow[led % 3][f]), bandTicks, 100);
        }
        return mode switch
        {
            "single" => new([Uniform(colours.Length == 0 ? Colors.White : colours[0])], 10, brightness),
            "multi" => new(Frames(1, (led, _) => led % 3 < colours.Length ? At(led % 3) : new[] { Colors.Red, Colors.Lime, Hex("0080FF") }[led % 3]), 10, brightness),
            "rotation" => new(Frames(6, (led, f) => At((led + f) % Leds)), ticks, brightness),
            "flow" => new(Frames(6, (led, f) => Spectrum[(led + f) % Leds]), ticks, brightness),
            "breathing" => new(Frames(Math.Max(1, Math.Min(5, colours.Length)) * 2, (_, f) => f % 2 == 0 ? At(f / 2) : Colors.Black), ticks, brightness),
            _ => new([Uniform(Colors.Black)], 10, brightness)
        };
    }

#if DEBUG
    internal static Color[] SampleForVerification(string mode, string speed, int brightness, string[] palette, int preset, long elapsedMs)
    {
        var sample = Make(mode, speed, brightness, palette, preset);
        return Enumerable.Range(0, Leds).Select(led => sample.Sample(led, elapsedMs)).ToArray();
    }
#endif
}
