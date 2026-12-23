using System.Windows;
using System.Windows.Media;

namespace FileExplorer.Thermals;

// THERM-57: scalable schematic shapes for the Components map, matching the owner's shape sheet. Each shape is built
// once in its design coordinate space as frozen WPF geometry and cached per (shape, quantized size) with a frozen
// ScaleTransform so repeated frames allocate nothing and pen thickness stays constant on screen.
internal static class ComponentShapes
{
    internal enum ShapeKind
    {
        CpuPackage,
        Dimm,
        GpuBoard,
        FanFrame,
        FanRotor,
        M2,
        M2Plain,
        UsbEnclosure,
        SataEnclosure,
        Chip,
    }

    internal sealed record Parts(Geometry Body, Geometry Outline, Geometry Detail);

    private readonly record struct CacheKey(ShapeKind Kind, int W, int H);

    private static readonly Dictionary<ShapeKind, (double W, double H, Parts Base)> Templates = new()
    {
        [ShapeKind.CpuPackage] = (100, 100, BuildCpuPackage()),
        [ShapeKind.Dimm] = (28, 260, BuildDimm()),
        [ShapeKind.GpuBoard] = (500, 150, BuildGpuBoard()),
        [ShapeKind.FanFrame] = (100, 100, BuildFanFrame()),
        [ShapeKind.FanRotor] = (2, 2, BuildFanRotor()),
        [ShapeKind.M2] = (300, 50, BuildM2(withChips: true)),
        [ShapeKind.M2Plain] = (300, 50, BuildM2(withChips: false)),
        [ShapeKind.UsbEnclosure] = (300, 50, BuildUsbEnclosure()),
        [ShapeKind.SataEnclosure] = (300, 50, BuildSataEnclosure()),
        [ShapeKind.Chip] = (44, 44, BuildChip()),
    };

    private static readonly object CacheLock = new();
    private static readonly Dictionary<CacheKey, Parts> ScaledCache = new();
    private const int MaxCacheEntries = 512;

    internal static ShapeKind DriveShape(string bus, bool withChips) => bus switch
    {
        "usb" => ShapeKind.UsbEnclosure,
        "sata" => ShapeKind.SataEnclosure,
        _ => withChips ? ShapeKind.M2 : ShapeKind.M2Plain,
    };

    /// Returns frozen geometries scaled to <paramref name="size"/> (for FanRotor, <paramref name="size"/> is diameter).
    internal static Parts Get(ShapeKind kind, Size size)
    {
        int wq = Math.Max(1, (int)Math.Round(size.Width * 2));
        int hq = Math.Max(1, (int)Math.Round(size.Height * 2));
        var key = new CacheKey(kind, wq, hq);
        lock (CacheLock)
        {
            if (ScaledCache.TryGetValue(key, out var cached)) return cached;
            var (dw, dh, src) = Templates[kind];
            double sx = (wq / 2.0) / dw, sy = (hq / 2.0) / dh;
            var xform = new ScaleTransform(sx, sy);
            xform.Freeze();
            var scaled = new Parts(Scale(src.Body, xform), Scale(src.Outline, xform), Scale(src.Detail, xform));
            if (ScaledCache.Count >= MaxCacheEntries) ScaledCache.Clear();
            ScaledCache[key] = scaled;
            return scaled;
        }
    }

    internal static Parts CpuPackage(Size size) => Get(ShapeKind.CpuPackage, size);
    internal static Parts Dimm(Size size) => Get(ShapeKind.Dimm, size);
    internal static Parts GpuBoard(Size size) => Get(ShapeKind.GpuBoard, size);
    internal static Parts FanFrame(Size size) => Get(ShapeKind.FanFrame, size);
    internal static Parts FanRotor(double radius) => Get(ShapeKind.FanRotor, new Size(radius * 2, radius * 2));
    internal static Parts M2(Size size, bool withChips = true) => Get(withChips ? ShapeKind.M2 : ShapeKind.M2Plain, size);
    internal static Parts UsbEnclosure(Size size) => Get(ShapeKind.UsbEnclosure, size);
    internal static Parts SataEnclosure(Size size) => Get(ShapeKind.SataEnclosure, size);
    internal static Parts Chip(Size size) => Get(ShapeKind.Chip, size);

    private static Geometry Scale(Geometry source, Transform transform)
    {
        if (source == null) return null;
        var clone = source.CloneCurrentValue();
        clone.Transform = transform;
        clone.Freeze();
        return clone;
    }

    private static StreamGeometry Make(Action<StreamGeometryContext> draw)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open()) draw(ctx);
        g.Freeze();
        return g;
    }

    private static void RoundedRect(StreamGeometryContext ctx, double x, double y, double w, double h, double r, bool filled = true)
    {
        r = Math.Min(r, Math.Min(w, h) / 2);
        ctx.BeginFigure(new Point(x + r, y), filled, isClosed: true);
        ctx.LineTo(new Point(x + w - r, y), true, false);
        ctx.ArcTo(new Point(x + w, y + r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        ctx.LineTo(new Point(x + w, y + h - r), true, false);
        ctx.ArcTo(new Point(x + w - r, y + h), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        ctx.LineTo(new Point(x + r, y + h), true, false);
        ctx.ArcTo(new Point(x, y + h - r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        ctx.LineTo(new Point(x, y + r), true, false);
        ctx.ArcTo(new Point(x + r, y), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
    }

    private static void Circle(StreamGeometryContext ctx, double cx, double cy, double r, bool filled = false)
    {
        ctx.BeginFigure(new Point(cx + r, cy), filled, isClosed: true);
        ctx.ArcTo(new Point(cx - r, cy), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        ctx.ArcTo(new Point(cx + r, cy), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
    }

    private static void Line(StreamGeometryContext ctx, double x1, double y1, double x2, double y2)
    {
        ctx.BeginFigure(new Point(x1, y1), isFilled: false, isClosed: false);
        ctx.LineTo(new Point(x2, y2), true, false);
    }

    // CPU package: rounded outer square (0..100), chamfered inner lid (7..93), pins on all four sides (-7..0 / 100..107).
    private static Parts BuildCpuPackage()
    {
        var body = Make(ctx => RoundedRect(ctx, 0, 0, 100, 100, 7));
        var detail = Make(ctx =>
        {
            // Chamfered inner heat-spreader lid.
            const double i = 7, c = 5;
            ctx.BeginFigure(new Point(i + c, i), false, true);
            ctx.LineTo(new Point(100 - i - c, i), true, false);
            ctx.LineTo(new Point(100 - i, i + c), true, false);
            ctx.LineTo(new Point(100 - i, 100 - i - c), true, false);
            ctx.LineTo(new Point(100 - i - c, 100 - i), true, false);
            ctx.LineTo(new Point(i + c, 100 - i), true, false);
            ctx.LineTo(new Point(i, 100 - i - c), true, false);
            ctx.LineTo(new Point(i, i + c), true, false);
            // Pins along all four sides.
            const int count = 13;
            for (int k = 0; k < count; k++)
            {
                double p = 11 + k * (78.0 / (count - 1));
                Line(ctx, p, 0, p, -7);
                Line(ctx, p, 100, p, 107);
                Line(ctx, 0, p, -7, p);
                Line(ctx, 100, p, 107, p);
            }
        });
        return new(body, body, detail);
    }

    // DIMM: vertical stick (0..28 x 0..260) with left edge notch, edge pins sticking left (-4..0), and 3+3 chips
    // leaving the middle clear for the module temperature.
    private static Parts BuildDimm()
    {
        var body = Make(ctx =>
        {
            ctx.BeginFigure(new Point(2, 0), true, true);
            ctx.LineTo(new Point(26, 0), true, false);
            ctx.ArcTo(new Point(28, 2), new Size(2, 2), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(28, 258), true, false);
            ctx.ArcTo(new Point(26, 260), new Size(2, 2), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(2, 260), true, false);
            ctx.ArcTo(new Point(0, 258), new Size(2, 2), 0, false, SweepDirection.Clockwise, true, false);
            // Key notch on the left edge just below the middle.
            ctx.LineTo(new Point(0, 140), true, false);
            ctx.LineTo(new Point(3.5, 137), true, false);
            ctx.LineTo(new Point(3.5, 129), true, false);
            ctx.LineTo(new Point(0, 126), true, false);
            ctx.LineTo(new Point(0, 2), true, false);
            ctx.ArcTo(new Point(2, 0), new Size(2, 2), 0, false, SweepDirection.Clockwise, true, false);
        });
        var detail = Make(ctx =>
        {
            // Three chips above and three below the middle temperature gap (y = 108..152).
            double[] chipY = [10, 42, 74, 158, 190, 222];
            foreach (double y in chipY) RoundedRect(ctx, 7, y, 16, 24, 1.5, filled: false);
            // Edge connector pins along the left edge, skipping the notch.
            for (double y = 8; y <= 120; y += 5) Line(ctx, -4, y, 0, y);
            for (double y = 146; y <= 252; y += 5) Line(ctx, -4, y, 0, y);
        });
        return new(body, body, detail);
    }

    // GPU board (0..500 x 0..150): chamfered shroud, left PCIe I/O bracket with 3 ports, bottom PCIe edge connector.
    private static Parts BuildGpuBoard()
    {
        var body = Make(ctx =>
        {
            ctx.BeginFigure(new Point(14, 0), true, true);
            ctx.LineTo(new Point(480, 0), true, false);
            ctx.LineTo(new Point(500, 20), true, false);
            ctx.LineTo(new Point(500, 130), true, false);
            ctx.LineTo(new Point(480, 150), true, false);
            ctx.LineTo(new Point(14, 150), true, false);
            ctx.LineTo(new Point(0, 136), true, false);
            ctx.LineTo(new Point(0, 14), true, false);
        });
        var outline = Make(ctx =>
        {
            // Main shroud outline.
            ctx.BeginFigure(new Point(14, 0), false, true);
            ctx.LineTo(new Point(480, 0), true, false);
            ctx.LineTo(new Point(500, 20), true, false);
            ctx.LineTo(new Point(500, 130), true, false);
            ctx.LineTo(new Point(480, 150), true, false);
            ctx.LineTo(new Point(14, 150), true, false);
            ctx.LineTo(new Point(0, 136), true, false);
            ctx.LineTo(new Point(0, 14), true, false);
            // PCIe I/O bracket on the left.
            ctx.BeginFigure(new Point(-32, -14), false, false);
            ctx.LineTo(new Point(-16, -14), true, false);
            ctx.LineTo(new Point(-8, -4), true, false);
            ctx.LineTo(new Point(-8, 164), true, false);
            ctx.LineTo(new Point(-18, 164), true, false);
            ctx.LineTo(new Point(-18, -6), true, false);
            ctx.LineTo(new Point(-32, -6), true, false);
            ctx.LineTo(new Point(-32, -14), true, false);
        });
        var detail = Make(ctx =>
        {
            // Three display ports on the bracket.
            RoundedRect(ctx, -26, 22, 8, 22, 2, filled: false);
            RoundedRect(ctx, -26, 62, 8, 22, 2, filled: false);
            RoundedRect(ctx, -26, 102, 8, 22, 2, filled: false);
            // Recessed shroud bevel lines (top and bottom left-center).
            ctx.BeginFigure(new Point(22, 0), false, false);
            ctx.LineTo(new Point(36, 12), true, false);
            ctx.LineTo(new Point(142, 12), true, false);
            ctx.LineTo(new Point(156, 0), true, false);
            ctx.BeginFigure(new Point(22, 150), false, false);
            ctx.LineTo(new Point(36, 138), true, false);
            ctx.LineTo(new Point(162, 138), true, false);
            ctx.LineTo(new Point(176, 150), true, false);
            // PCIe edge connector on the bottom with key notch and gold-finger lines.
            ctx.BeginFigure(new Point(64, 150), false, false);
            ctx.LineTo(new Point(64, 164), true, false);
            ctx.LineTo(new Point(96, 164), true, false);
            ctx.LineTo(new Point(96, 158), true, false);
            ctx.LineTo(new Point(104, 158), true, false);
            ctx.LineTo(new Point(104, 164), true, false);
            ctx.LineTo(new Point(248, 164), true, false);
            ctx.LineTo(new Point(248, 150), true, false);
            for (double x = 70; x <= 92; x += 6) Line(ctx, x, 150, x, 164);
            for (double x = 110; x <= 242; x += 6) Line(ctx, x, 150, x, 164);
        });
        return new(body, outline, detail);
    }

    // Fan frame: rounded square (0..100), circular opening (r=39), 4 corner screw holes.
    private static Parts BuildFanFrame()
    {
        var body = Make(ctx => RoundedRect(ctx, 0, 0, 100, 100, 10));
        var outline = Make(ctx =>
        {
            RoundedRect(ctx, 0, 0, 100, 100, 10, filled: false);
            Circle(ctx, 10, 10, 3.5);
            Circle(ctx, 90, 10, 3.5);
            Circle(ctx, 10, 90, 3.5);
            Circle(ctx, 90, 90, 3.5);
        });
        var detail = Make(ctx => Circle(ctx, 50, 50, 39));
        return new(body, outline, detail);
    }

    // Fan rotor: centred on (0, 0) with radius 1.0, hub + 5 curved swept blades.
    private static Parts BuildFanRotor()
    {
        const double hub = 0.22, tip = 0.94;
        const int blades = 5;
        var body = Make(ctx => Circle(ctx, 0, 0, hub, filled: true));
        var outline = Make(ctx =>
        {
            Circle(ctx, 0, 0, hub, filled: false);
            double step = 2 * Math.PI / blades;
            for (int k = 0; k < blades; k++)
            {
                double a0 = k * step;
                double a1 = a0 + step * 0.56;
                var p0 = new Point(Math.Cos(a0) * hub, Math.Sin(a0) * hub);
                var pTip1 = new Point(Math.Cos(a0 + 0.52) * tip, Math.Sin(a0 + 0.52) * tip);
                var pTip2 = new Point(Math.Cos(a1 + 0.58) * tip, Math.Sin(a1 + 0.58) * tip);
                var p1 = new Point(Math.Cos(a1) * hub, Math.Sin(a1) * hub);
                var c1 = new Point(Math.Cos(a0 + 0.14) * 0.62, Math.Sin(a0 + 0.14) * 0.62);
                var c2 = new Point(Math.Cos(a1 + 0.26) * 0.68, Math.Sin(a1 + 0.26) * 0.68);
                ctx.BeginFigure(p0, isFilled: false, isClosed: false);
                ctx.QuadraticBezierTo(c1, pTip1, true, false);
                ctx.ArcTo(pTip2, new Size(tip, tip), 0, false, SweepDirection.Clockwise, true, false);
                ctx.QuadraticBezierTo(c2, p1, true, false);
            }
        });
        return new(body, outline, null);
    }

    // M.2 NVMe stick (0..300 x 0..50): semicircular screw notch on left, edge pins on right (300..311), optional 4 chips.
    private static Parts BuildM2(bool withChips)
    {
        var body = Make(ctx =>
        {
            const double r = 4, nr = 7;
            ctx.BeginFigure(new Point(r, 0), true, true);
            ctx.LineTo(new Point(300 - r, 0), true, false);
            ctx.ArcTo(new Point(300, r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(300, 50 - r), true, false);
            ctx.ArcTo(new Point(300 - r, 50), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(r, 50), true, false);
            ctx.ArcTo(new Point(0, 50 - r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(0, 25 + nr), true, false);
            ctx.ArcTo(new Point(0, 25 - nr), new Size(nr, nr), 0, false, SweepDirection.Counterclockwise, true, false);
            ctx.LineTo(new Point(0, r), true, false);
            ctx.ArcTo(new Point(r, 0), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        });
        var detail = Make(ctx =>
        {
            if (withChips)
                for (int i = 0; i < 4; i++) RoundedRect(ctx, 146 + i * 24, 13, 20, 24, 2, filled: false);
            // Edge connector pins on the right, with an M-key gap near the bottom.
            for (double y = 6; y <= 34; y += 4) Line(ctx, 300, y, 311, y);
            for (double y = 42; y <= 46; y += 4) Line(ctx, 300, y, 311, y);
        });
        return new(body, body, detail);
    }

    // USB enclosure (0..300 x 0..50): rounded pill enclosure with a USB-C port on the left.
    private static Parts BuildUsbEnclosure()
    {
        var body = Make(ctx => RoundedRect(ctx, 0, 0, 300, 50, 7));
        var detail = Make(ctx =>
        {
            RoundedRect(ctx, 12, 18, 26, 14, 7, filled: false);
            Line(ctx, 18, 25, 32, 25);
        });
        return new(body, body, detail);
    }

    // SATA 2.5-inch enclosure (0..300 x 0..50): chamfered top-right corner, 4 screw holes, bottom SATA connectors.
    private static Parts BuildSataEnclosure()
    {
        var body = Make(ctx =>
        {
            const double r = 5;
            ctx.BeginFigure(new Point(r, 0), true, true);
            ctx.LineTo(new Point(286, 0), true, false);
            ctx.LineTo(new Point(300, 14), true, false);
            ctx.LineTo(new Point(300, 50 - r), true, false);
            ctx.ArcTo(new Point(300 - r, 50), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(r, 50), true, false);
            ctx.ArcTo(new Point(0, 50 - r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(0, r), true, false);
            ctx.ArcTo(new Point(r, 0), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        });
        var detail = Make(ctx =>
        {
            Circle(ctx, 10, 10, 2);
            Circle(ctx, 286, 10, 2);
            Circle(ctx, 10, 40, 2);
            Circle(ctx, 288, 40, 2);
            // Power and data SATA connectors on the bottom edge.
            RoundedRect(ctx, 64, 50, 72, 5, 0.5, filled: false);
            for (double x = 70; x <= 130; x += 6) Line(ctx, x, 50, x, 55);
            RoundedRect(ctx, 152, 50, 48, 5, 0.5, filled: false);
            for (double x = 158; x <= 194; x += 6) Line(ctx, x, 50, x, 55);
        });
        return new(body, body, detail);
    }

    // IC / VRAM chip (0..44 x 0..44): rounded square, pin-1 bar, short pins on all four sides.
    private static Parts BuildChip()
    {
        var body = Make(ctx => RoundedRect(ctx, 0, 0, 44, 44, 4));
        var detail = Make(ctx =>
        {
            Line(ctx, 8, 9, 15, 9);
            const int count = 4;
            for (int k = 0; k < count; k++)
            {
                double p = 10 + k * (24.0 / (count - 1));
                Line(ctx, p, 0, p, -4);
                Line(ctx, p, 44, p, 48);
                Line(ctx, 0, p, -4, p);
                Line(ctx, 44, p, 48, p);
            }
        });
        return new(body, body, detail);
    }
}
