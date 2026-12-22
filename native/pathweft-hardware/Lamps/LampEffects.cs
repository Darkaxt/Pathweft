// LN-16 (docs/LENOVO.md): the eleven LampArray effects and smooth transitions.
// after Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// Utils/LampEffects/BaseLampEffect.cs, BasicEffects.cs, AdvancedEffects.cs, AuroraSyncEffect.cs,
// Controllers/LampArrayController.cs, Pages/LampArrayRGBKeyboardPage.xaml.cs.
using System.Globalization;

namespace Pathweft.Hardware.Lamps;

internal readonly record struct LampBounds(double MinX, double MinY, double Width, double Height)
{
    public double CenterX => MinX + Width / 2.0;
    public double CenterY => MinY + Height / 2.0;

    public static LampBounds From(LampInfo[] lamps, LampArrayAttributes attrs)
    {
        if (lamps.Length == 0) return new(0, 0, Math.Max(0.01, attrs.WidthUm / 1_000_000.0), Math.Max(0.01, attrs.HeightUm / 1_000_000.0));
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var l in lamps)
        {
            if (l.X < minX) minX = l.X;
            if (l.Y < minY) minY = l.Y;
            if (l.X > maxX) maxX = l.X;
            if (l.Y > maxY) maxY = l.Y;
        }
        double w = Math.Max(maxX - minX, attrs.WidthUm / 1_000_000.0);
        double h = Math.Max(maxY - minY, attrs.HeightUm / 1_000_000.0);
        if (w < 0.01) w = 0.45;
        if (h < 0.01) h = 0.15;
        return new(minX, minY, w, h);
    }
}

internal sealed class LampScreenFrame
{
    public int Columns { get; init; }
    public int Rows { get; init; }
    public byte[] Colours { get; init; }
}

internal abstract class LampEffectInstance
{
    public abstract bool IsAnimated { get; }
    public virtual bool NeedsScreen => false;
    public abstract LampRgb Sample(int index, double x, double y, double time, LampBounds bounds, LampScreenFrame screen);

    protected static LampRgb Lerp(LampRgb a, LampRgb b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new(
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
    }

    protected static LampRgb Scale(LampRgb c, double factor)
    {
        factor = Math.Clamp(factor, 0, 1);
        return new((byte)(c.R * factor), (byte)(c.G * factor), (byte)(c.B * factor));
    }

    protected static double EaseInOut(double t) => t < 0.5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2;
    protected static double EaseOut(double t) => 1 - (1 - t) * (1 - t);

    protected static LampRgb HsvToRgb(double h, double s, double v)
    {
        h %= 360;
        if (h < 0) h += 360;
        double c = v * s;
        double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        double m = v - c;
        double r, g, b;
        if (h < 60) { r = c; g = x; b = 0; }
        else if (h < 120) { r = x; g = c; b = 0; }
        else if (h < 180) { r = 0; g = c; b = x; }
        else if (h < 240) { r = 0; g = x; b = c; }
        else if (h < 300) { r = x; g = 0; b = c; }
        else { r = c; g = 0; b = x; }
        return new((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
}

internal static class LampEffects
{
    public static readonly string[] Types =
    [
        "static", "breathing", "wave", "rainbow", "rainbow_wave", "spiral_rainbow",
        "meteor", "ripple", "sparkle", "gradient", "screen"
    ];

    public static bool TryParseHex(string hex, out LampRgb rgb)
    {
        rgb = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        string s = hex.Trim().TrimStart('#');
        if (s.Length == 6 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v))
        {
            rgb = new((byte)(v >> 16), (byte)(v >> 8), (byte)v);
            return true;
        }
        return false;
    }

    public static LampRgb ParseHex(string hex, LampRgb fallback)
        => TryParseHex(hex, out var rgb) ? rgb : fallback;

    public static string ToHex(LampRgb c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";

    public static LampRgb ApplyBrightness(LampRgb c, int brightness)
    {
        double f = Math.Clamp(brightness, 0, 100) / 100.0;
        return new((byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f));
    }

    public static LampRgb Blend(LampRgb a, LampRgb b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new(
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
    }

    public static LampEffectInstance Create(LampEffectSpec spec, int? seed = null)
    {
        var colours = (spec.Colours ?? []).Select(h => ParseHex(h, new(255, 255, 255))).ToArray();
        var c1 = colours.Length > 0 ? colours[0] : new LampRgb(255, 255, 255);
        var c2 = colours.Length > 1 ? colours[1] : new LampRgb(0, 0, 0);
        string dir = spec.Direction ?? "right";
        return spec.Type switch
        {
            "static" => new StaticLampEffect(c1),
            "breathing" => new BreathingLampEffect(c1),
            "wave" => new WaveLampEffect(c1, c2, dir),
            "rainbow" => new RainbowLampEffect(),
            "rainbow_wave" => new RainbowWaveLampEffect(dir),
            "spiral_rainbow" => new SpiralRainbowLampEffect(),
            "meteor" => new MeteorLampEffect(c1, seed),
            "ripple" => new RippleLampEffect(c1, seed),
            "sparkle" => new SparkleLampEffect(c1, seed),
            "gradient" => new GradientLampEffect(colours.Length > 0 ? colours : [c1, new LampRgb(0, 128, 255)], dir),
            "screen" => new ScreenLampEffect(),
            _ => new StaticLampEffect(c1),
        };
    }

    private sealed class StaticLampEffect(LampRgb colour) : LampEffectInstance
    {
        public override bool IsAnimated => false;
        public override LampRgb Sample(int index, double x, double y, double time, LampBounds bounds, LampScreenFrame screen) => colour;
    }

    private sealed class BreathingLampEffect(LampRgb colour) : LampEffectInstance
    {
        // Matches toolkit's LampArrayRGBKeyboardPage.xaml.cs (period 2.0 s).
        private const double Period = 2.0;
        public override bool IsAnimated => true;
        public override LampRgb Sample(int index, double x, double y, double time, LampBounds bounds, LampScreenFrame screen)
        {
            double t = (time % Period) / Period;
            double intensity = Math.Sin(t * Math.PI * 2) * 0.5 + 0.5;
            intensity = 0.2 + EaseInOut(intensity) * 0.8;
            return Scale(colour, intensity);
        }
    }

    private sealed class WaveLampEffect(LampRgb c1, LampRgb c2, string direction) : LampEffectInstance
    {
        private const double Period = 2.0;
        public override bool IsAnimated => true;
        public override LampRgb Sample(int index, double x, double y, double time, LampBounds bounds, LampScreenFrame screen)
        {
            // The toolkit divides metres by 500 and 800 (mixing mm and m). Normalizing by the device's bounding box makes
            // the wave span the device cleanly regardless of its physical size.
            double u = (x - bounds.MinX) / bounds.Width;
            double v = (y - bounds.MinY) / bounds.Height;
            double pos = direction switch
            {
                "left" => u,
                "down" => -v,
                "up" => v,
                _ => -u, // "right": phase moves left-to-right as time increases
            };
            double wave1 = Math.Sin((time / Period + pos) * Math.PI * 2) * 0.5 + 0.5;
            double wave2 = Math.Sin((time / Period + pos * 0.625) * Math.PI * 2) * 0.3 + 0.5;
            double wave = EaseInOut((wave1 + wave2) / 2.0);
            return Lerp(c1, c2, wave);
        }
    }

    private sealed class RainbowLampEffect : LampEffectInstance
    {
        // Matches toolkit's LampArrayRGBKeyboardPage.xaml.cs (period 4.0 s); positions in mm so the spatial spread matches.
        private const double Period = 4.0;
        public override bool IsAnimated => true;
        public override LampRgb Sample(int index, double x, double y, double time, LampBounds bounds, LampScreenFrame screen)
        {
            double hue = time / Period * 360.0 + (x * 1000.0) / 5.0 + (y * 1000.0) / 10.0;
            double sat = 0.9 + Math.Sin(time * 2) * 0.1;
            double val = 0.9 + Math.Sin(time * 3) * 0.1;
            return HsvToRgb(hue, sat, val);
        }
    }

    private sealed class RainbowWaveLampEffect(string direction) : LampEffectInstance
    {
        private const double Speed = 1.0, ScaleFactor = 2.0;
        public override bool IsAnimated => true;
        public override LampRgb Sample(int index, double x, double y, double time, LampBounds bounds, LampScreenFrame screen)
        {
            double pos = direction switch
            {
                "left" => -x,
                "down" => y,
                "up" => -y,
                _ => x, // "right" (toolkit LeftToRight): constant hue moves right as time increases
            };
            double hueVal = -time * Speed * 0.2 + pos * ScaleFactor;
            double hue = ((hueVal % 1.0) + 1.0) % 1.0 * 360.0;
            return HsvToRgb(hue, 1.0, 1.0);
        }
    }

    private sealed class SpiralRainbowLampEffect : LampEffectInstance
    {
        private const double Speed = 1.0, Density = 5.0;
        public override bool IsAnimated => true;
        public override LampRgb Sample(int index, double x, double y, double time, LampBounds bounds, LampScreenFrame screen)
        {
            double dx = x - bounds.CenterX;
            double dy = y - bounds.CenterY;
            double angle = Math.Atan2(dy, dx) / (2 * Math.PI);
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double hueVal = angle + time * Speed * 0.2 + dist * Density * 2.0;
            double hue = ((hueVal % 1.0) + 1.0) % 1.0 * 360.0;
            return HsvToRgb(hue, 1.0, 1.0);
        }
    }

    private sealed class MeteorLampEffect(LampRgb colour, int? seed) : LampEffectInstance
    {
        private sealed class Meteor { public double StartTime, StartY, Speed; }
        private readonly Random random = seed is int s ? new(s) : new();
        private readonly List<Meteor> meteors = [];
        // Matches toolkit's LampArrayRGBKeyboardPage.xaml.cs (3 meteors, speed 2.0).
        private const int Count = 3;
        private const double BaseSpeed = 2.0;
        public override bool IsAnimated => true;

        public override LampRgb Sample(int index, double x, double y, double time, LampBounds bounds, LampScreenFrame screen)
        {
            while (meteors.Count < Count)
            {
                meteors.Add(new()
                {
                    StartTime = time + random.NextDouble() * 2.0,
                    StartY = bounds.MinY + random.NextDouble() * bounds.Height,
                    Speed = BaseSpeed * (0.8 + random.NextDouble() * 0.4),
                });
            }
            double maxIntensity = 0;
            foreach (var m in meteors)
            {
                if (time < m.StartTime) continue;
                double meteorX = bounds.MinX + (time - m.StartTime) * m.Speed;
                if (meteorX > bounds.MinX + bounds.Width + 0.15)
                {
                    m.StartTime = time + random.NextDouble() * 1.0;
                    m.StartY = bounds.MinY + random.NextDouble() * bounds.Height;
                    continue;
                }
                double dx = x - meteorX;
                double dy = y - m.StartY;
                if (dx is > -0.15 and < 0.05 && Math.Abs(dy) < 0.05)
                {
                    double intensity = dx < 0 ? 1.0 - Math.Abs(dx) / 0.15 : 1.0 - dx / 0.05;
                    intensity *= 1.0 - Math.Abs(dy) / 0.05;
                    intensity = Math.Pow(Math.Clamp(intensity, 0, 1), 2.0);
                    if (intensity > maxIntensity) maxIntensity = intensity;
                }
            }
            return Scale(colour, maxIntensity);
        }
    }

    private sealed class RippleLampEffect(LampRgb colour, int? seed) : LampEffectInstance
    {
        private sealed class Ripple { public double StartTime, CenterX, CenterY; }
        private readonly Random random = seed is int s ? new(s) : new();
        private readonly List<Ripple> ripples = [];
        // Matches toolkit's LampArrayRGBKeyboardPage.xaml.cs (period 2.0 s).
        private const double Period = 2.0;
        private const int MaxRipples = 3;
        public override bool IsAnimated => true;

        public override LampRgb Sample(int index, double x, double y, double time, LampBounds bounds, LampScreenFrame screen)
        {
            if (ripples.Count == 0 || time - ripples[^1].StartTime > Period)
            {
                if (ripples.Count >= MaxRipples) ripples.RemoveAt(0);
                ripples.Add(new()
                {
                    StartTime = time,
                    CenterX = bounds.MinX + random.NextDouble() * bounds.Width,
                    CenterY = bounds.MinY + random.NextDouble() * bounds.Height,
                });
            }
            double maxIntensity = 0;
            foreach (var r in ripples)
            {
                double elapsed = time - r.StartTime;
                double radius = elapsed * 0.2;
                double dx = x - r.CenterX;
                double dy = y - r.CenterY;
                double diff = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - radius);
                if (diff < 0.03)
                {
                    double intensity = (1.0 - diff / 0.03) * Math.Max(0, 1.0 - elapsed / 2.0);
                    if (intensity > maxIntensity) maxIntensity = intensity;
                }
            }
            return Scale(colour, maxIntensity);
        }
    }

    private sealed class SparkleLampEffect(LampRgb colour, int? seed) : LampEffectInstance
    {
        private readonly Random random = seed is int s ? new(s) : new();
        private readonly Dictionary<int, double> sparkles = [];
        // Matches toolkit's LampArrayRGBKeyboardPage.xaml.cs (density 0.5).
        private const double Density = 0.5;
        public override bool IsAnimated => true;

        public override LampRgb Sample(int index, double x, double y, double time, LampBounds bounds, LampScreenFrame screen)
        {
            if (!sparkles.ContainsKey(index) && random.NextDouble() < Density * 0.01)
                sparkles[index] = time;
            if (sparkles.TryGetValue(index, out double start))
            {
                double elapsed = time - start;
                if (elapsed > 0.5) { sparkles.Remove(index); return default; }
                return Scale(colour, EaseOut(1.0 - elapsed / 0.5));
            }
            return default;
        }
    }

    private sealed class GradientLampEffect(LampRgb[] colours, string direction) : LampEffectInstance
    {
        public override bool IsAnimated => false;
        public override LampRgb Sample(int index, double x, double y, double time, LampBounds bounds, LampScreenFrame screen)
        {
            if (colours.Length == 0) return default;
            if (colours.Length == 1) return colours[0];
            // The toolkit divides metres by 2200 and 800 (mixing mm and m). Normalizing by the device's bounding box spans
            // the gradient across the device.
            double u = Math.Clamp((x - bounds.MinX) / bounds.Width, 0, 1);
            double v = Math.Clamp((y - bounds.MinY) / bounds.Height, 0, 1);
            double pos = direction switch
            {
                "left" => 1.0 - u,
                "down" => v,
                "up" => 1.0 - v,
                _ => u, // "right" (toolkit LeftToRight)
            };
            double segSize = 1.0 / (colours.Length - 1);
            int segIdx = Math.Clamp((int)(pos / segSize), 0, colours.Length - 2);
            double segPos = (pos - segIdx * segSize) / segSize;
            return Lerp(colours[segIdx], colours[segIdx + 1], segPos);
        }
    }

    private sealed class ScreenLampEffect : LampEffectInstance
    {
        public override bool IsAnimated => false;
        public override bool NeedsScreen => true;
        public override LampRgb Sample(int index, double x, double y, double time, LampBounds bounds, LampScreenFrame screen)
        {
            if (screen == null || screen.Columns <= 0 || screen.Rows <= 0 || screen.Colours == null) return default;
            double u = Math.Clamp(0.5 + (x - bounds.CenterX) / bounds.Width, 0, 0.999);
            double v = Math.Clamp(0.5 + (y - bounds.CenterY) / bounds.Height, 0, 0.999);
            int px = (int)(u * screen.Columns);
            int py = (int)(v * screen.Rows);
            int off = (py * screen.Columns + px) * 3;
            return off + 2 < screen.Colours.Length ? new(screen.Colours[off], screen.Colours[off + 1], screen.Colours[off + 2]) : default;
        }
    }
}
