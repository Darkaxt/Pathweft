using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer.Thermals;

// THERM-23: the Thermals page's Components tab. A generic PC drawn as a board with its parts (the CPU with a cell per core,
// the memory modules, the GPU with its die and memory, the drives, the fans and the cooler), each part coloured by its
// temperature and glowing like a heat map: Accent when cool, NetworkAllowed, TransferWarn from the part's warm limit,
// RiskHigh from its hot limit (the CPU and GPU use the Thermals settings' limits). Parts without a reading are not drawn,
// except the CPU, the GPU and the memory, which show their load instead, and a drive that reports none (shown as --°C). A drawing of the actual machine can replace the
// generic layout later.
internal sealed class ComponentsMap : FrameworkElement
{
    internal sealed record Box(string Kind, string Name, Rect Area, double? Temp, (int Warn, int Hot) Limits, string Detail, string Bus = null, double? Rpm = null, double? MaxRpm = null);
    private sealed record RotorItem(string Key, DrawingVisual Visual, RotateTransform Rotate, double DegPerSec);

    const double W = 1000, H = 600;
    readonly VisualCollection visuals;
    readonly List<RotorItem> rotors = [];
    readonly Dictionary<string, double> rotorAngles = [];
    HardwareSnapshot now;
    CoolerSnapshot cooler;
    ThermalsSettings.Values settings = ThermalsSettings.Read();
    Box[] boxes = [];
    Box hover;
    bool animating;
    long lastTick;

    internal ComponentsMap()
    {
        visuals = new(this);
        ClipToBounds = true; MinHeight = 260;
        AutomationProperties.SetName(this, "Components map");
        IsVisibleChanged += (_, _) => UpdateAnimation();
        Loaded += (_, _) => UpdateAnimation();
        Unloaded += (_, _) => StopAnimation();
    }

    protected override int VisualChildrenCount => visuals.Count;
    protected override Visual GetVisualChild(int index) => visuals[index];

    internal Box[] Boxes => boxes;
    /// The cool-to-hot scale with its labels and the board, as last drawn (verification).
    internal Rect LegendBounds { get; private set; } = Rect.Empty;
    internal Rect BoardBounds { get; private set; } = Rect.Empty;

    internal void Set(HardwareSnapshot snapshot, CoolerSnapshot coolerNow)
    {
        now = snapshot; cooler = coolerNow; settings = ThermalsSettings.Read();
        boxes = Layout();
        // The part under the pointer now, not the first one of the same name (two drives or modules can share one).
        if (hover != null) hover = IsMouseOver ? Hit(Mouse.GetPosition(this)) : null;
        RebuildRotors();
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        RebuildRotors();
    }

    static double RotorDegPerSec(double? rpm, double? max) => rpm is > 0 ? Math.Clamp(rpm.Value / (max is > 0 ? max.Value : 5000.0), 0, 1) * 720.0 : 0;

    void RebuildRotors()
    {
        visuals.Clear();
        rotors.Clear();
        if (boxes.Length == 0 || ActualWidth < 200 || ActualHeight < 120) { UpdateAnimation(); return; }
        Color accent = Find("Accent", Colors.SteelBlue);
        foreach (var b in boxes)
        {
            if (b.Kind is not ("cooler" or "fan" or "part_fan")) continue;
            var area = Map(b.Area);
            double radius = b.Kind == "part_fan" ? area.Width / 2 : area.Width * 0.36;
            if (radius < 2) continue;
            var centre = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
            // A fan on the CPU or the GPU takes that part's colour, as in the owner's mock-up; the others the accent.
            var on = b.Kind == "part_fan" ? boxes.FirstOrDefault(x => x.Kind == (b.Name.StartsWith("GPU", StringComparison.Ordinal) ? "gpu" : "cpu")) : null;
            Color colour = on?.Temp is { } t ? Heat(t, on.Limits) : accent;
            var hubFill = new SolidColorBrush(Color.FromArgb(0x48, colour.R, colour.G, colour.B)); hubFill.Freeze();
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(b == hover ? (byte)0xFF : (byte)0xE8, colour.R, colour.G, colour.B)), b == hover ? 2.2 : 1.6); pen.Freeze();
            var rotor = ComponentShapes.FanRotor(radius);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                if (rotor.Body != null) dc.DrawGeometry(hubFill, null, rotor.Body);
                if (rotor.Outline != null) dc.DrawGeometry(null, pen, rotor.Outline);
            }
            string key = b.Kind + "|" + b.Name;
            var rotate = new RotateTransform(rotorAngles.GetValueOrDefault(key));
            var group = new TransformGroup();
            group.Children.Add(rotate);
            group.Children.Add(new TranslateTransform(centre.X, centre.Y));
            visual.Transform = group;
            visuals.Add(visual);
            rotors.Add(new(key, visual, rotate, RotorDegPerSec(b.Rpm, b.MaxRpm)));
        }
        UpdateAnimation();
    }

    void UpdateAnimation()
    {
        bool enabled = SystemParameters.ClientAreaAnimation;
#if DEBUG
        if (AnimationsEnabledForVerification != null) enabled = AnimationsEnabledForVerification();
#endif
        bool want = IsVisible && IsLoaded && enabled && rotors.Any(r => r.DegPerSec > 0);
        if (want && !animating) { animating = true; lastTick = Stopwatch.GetTimestamp(); CompositionTarget.Rendering += OnFrame; }
        else if (!want && animating) StopAnimation();
    }

    void StopAnimation()
    {
        if (!animating) return;
        animating = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object sender, EventArgs e)
    {
        long nowTick = Stopwatch.GetTimestamp();
        double dt = Math.Min(0.1, Stopwatch.GetElapsedTime(lastTick, nowTick).TotalSeconds);
        lastTick = nowTick;
        AdvanceRotors(dt);
    }

    void AdvanceRotors(double dt)
    {
        if (dt <= 0) return;
        foreach (var r in rotors)
        {
            if (r.DegPerSec <= 0) continue;
            double next = (r.Rotate.Angle + r.DegPerSec * dt) % 360.0;
            r.Rotate.Angle = next;
            rotorAngles[r.Key] = next;
        }
    }

    static string T(double? t) => t is { } v ? v.ToString("0", CultureInfo.CurrentCulture) + "°C" : null;
    static string P(double? v) => v is { } x ? x.ToString("0", CultureInfo.CurrentCulture) + "%" : null;
    internal static string Speed(double rpm, double? max) => rpm.ToString("N0", CultureInfo.CurrentCulture) + " RPM" + (max is > 0 ? " · " + P(rpm / max.Value * 100) : "");

    /// A drive's name with control and padding characters removed (some USB bridges report only those); "USB drive" or
    /// "Drive" when nothing printable is left.
    internal static string DriveName(string name, bool usb)
    {
        string clean = string.Join(' ', new string((name ?? "").Select(c => char.IsControl(c) || c is '�' or ' ' ? ' ' : c).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return clean.Length > 0 ? clean : usb ? "USB drive" : "Drive";
    }

    /// The Fans section of the 1000 x 600 layout (beside the GPU, under the drives) and the room its fan names take.
    internal static readonly Rect FansArea = new(640, 400, 300, 150);
    const double FanLabels = 40;
    /// The laptop's CPU fan centred in the CPU block (in the strip right of its name when the cores fill the block) and its GPU
    /// fan centred in the free part of the GPU block left of the GPU memory; the speed shows under each (owner, 2026-12-15).
    internal static Rect? PartFanArea(string name, bool cores = false) => name switch
    {
        "CPU fan" => cores ? new Rect(250, 104, 40, 40) : new Rect(160, 170, 100, 100),
        "GPU fan" => new Rect(275, 415, 100, 100),
        _ => null,
    };

    /// The parts on the 1000 x 600 layout, in drawing order; the board first.
    Box[] Layout()
    {
        if (now?.Reading is not { } r) return [];
        var list = new List<Box>();
        var parts = now.Stale ? [] : r.Parts;
        double? Max(string kind) => parts.Where(p => p.Kind == kind).Select(p => (double?)p.Temp).Max();
        list.Add(new("board", "Board", new(20, 20, 960, 560), Max("board"), (60, 80),
            parts.Count(p => p.Kind == "board") is int n and > 1 ? $"Hottest of {n} board sensors" : null));
        list.Add(new("cpu", "CPU", new(80, 90, 260, 260), now.Stale ? null : r.CpuTemp, (settings.CpuWarn, settings.CpuHot), P(r.CpuLoad) is { } load ? "Load " + load : null));
        var cores = parts.Where(p => p.Kind == "cpu_core").ToArray();
        if (cores.Length > 0)
        {
            int cols = (int)Math.Ceiling(Math.Sqrt(cores.Length)), rows = (int)Math.Ceiling(cores.Length / (double)cols);
            double cw = 220.0 / cols, ch = 130.0 / rows; // below the load, inside the lid
            for (int i = 0; i < cores.Length; i++)
                list.Add(new("cpu_core", cores[i].Name, new(100 + i % cols * cw + 2, 196 + i / cols * ch + 2, cw - 4, ch - 4), cores[i].Temp, (settings.CpuWarn, settings.CpuHot), null));
        }
        // One stick per module that reports a temperature (two unnamed sticks with the load when none does); past four they
        // narrow to stay in the memory slot.
        var dimms = parts.Where(p => p.Kind == "memory").ToArray();
        int sticks = dimms.Length > 0 ? dimms.Length : 2;
        double stickPitch = sticks <= 2 ? 66 : 176.0 / Math.Max(4, sticks);
        string ram = r.RamLoad is { } used ? "In use " + P(used) : null;
        for (int i = 0; i < sticks; i++)
            list.Add(new("memory", i < dimms.Length ? dimms[i].Name : "Memory", new(384 + i * stickPitch, 90, stickPitch * 2 / 3, 260), i < dimms.Length ? dimms[i].Temp : null, (70, 85), ram));
        string gpuDetail = string.Join(" · ", new[] { P(r.GpuLoad) is { } l ? "Load " + l : null, T(r.GpuHotspot) is { } h ? "Hotspot " + h : null }.Where(s => s != null));
        list.Add(new("gpu", "GPU", new(80, 400, 500, 150), now.Stale ? null : r.GpuTemp, (settings.GpuWarn, settings.GpuHot), gpuDetail.Length > 0 ? gpuDetail : null));
        if (!now.Stale && r.GpuMemTemp is { } memTemp)
            for (int i = 0; i < 4; i++) list.Add(new("gpu_memory", "GPU memory", new(396 + i * 45, 456, 38, 38), memTemp, (85, 100), null));
        // Every drive, internal ones first and then USB ones (each group in the service's order); past four the rows narrow
        // to stay above the Fans section.
        var drives = parts.Where(p => p.Kind == "storage").OrderBy(p => p.Bus == "usb").ToArray();
        double drivePitch = drives.Length <= 4 ? 66 : (FansArea.Y - 30 - 90) / drives.Length;
        for (int i = 0; i < drives.Length; i++)
            // A drive reports its own internal sensor (the controller under load), not the case surface you touch; a drive
            // whose USB bridge passes only its thresholds has no reading and shows none, never a threshold.
            list.Add(new("storage", DriveName(drives[i].Name, drives[i].Bus == "usb"), new(640, 90 + i * drivePitch, 300, drivePitch * 50 / 66), drives[i].Temp, (55, 70),
                (drives[i].Temp == null ? "No temperature from the drive" : "Drive's internal sensor") + (drives[i].Bus == "usb" ? " · USB" : ""), Bus: drives[i].Bus));
        // The laptop's CPU and GPU fans sit on their own part (PartFanArea), with their speed and percent of top speed.
        foreach (var f in r.Fans)
            if (f.Rpm is { } rpm && PartFanArea(f.Name, cores.Length > 0) is { } on) list.Add(new("part_fan", f.Name, on, null, (0, 0), Speed(rpm, f.Max), Rpm: rpm, MaxRpm: f.Max));
        // Fans: the cooler first (Pathweft's control or THRM), then the board's other fans; up to four, spread
        // evenly and centred both ways in the Fans section, each with its speed and its percent of its top speed.
        var fans = new List<(string Name, string Detail, double? Rpm, double? Max)>();
        if (cooler is { State: CoolerState.Connected } c) fans.Add((c.Name, c.Rpm is int crpm ? Speed(crpm, c.TopRpm ?? CoolerClient.TopRpm) : null, c.Rpm, c.TopRpm ?? CoolerClient.TopRpm));
        foreach (var f in r.Fans) if (f.Rpm is { } rpm && PartFanArea(f.Name) == null) fans.Add((f.Name, Speed(rpm, f.Max), rpm, f.Max));
        int shown = Math.Min(4, fans.Count);
        double cell = FansArea.Width / Math.Max(1, shown), size = Math.Min(100, cell - 16), top = FansArea.Y + (FansArea.Height - size - FanLabels) / 2;
        for (int i = 0; i < shown; i++)
            list.Add(new(i == 0 && cooler is { State: CoolerState.Connected } ? "cooler" : "fan", fans[i].Name,
                new(FansArea.X + cell * (i + 0.5) - size / 2, top, size, size), null, (0, 0), fans[i].Detail, Rpm: fans[i].Rpm, MaxRpm: fans[i].Max));
        return list.ToArray();
    }

    Color Find(string key, Color fallback) => TryFindResource(key) is SolidColorBrush b ? b.Color : fallback;
    static Color Mix(Color a, Color b, double f) => Color.FromRgb((byte)(a.R + (b.R - a.R) * f), (byte)(a.G + (b.G - a.G) * f), (byte)(a.B + (b.B - a.B) * f));

    /// The heat colour: cool below warm - 25, green to warm - 10, orange at warm, red at hot.
    internal Color Heat(double temp, (int Warn, int Hot) limits)
    {
        Color cool = Find("Accent", Colors.SteelBlue), ok = Find("NetworkAllowed", Colors.SeaGreen), warm = Find("TransferWarn", Colors.Orange), hot = Find("RiskHigh", Colors.IndianRed);
        double w = limits.Warn, h = Math.Max(limits.Hot, limits.Warn + 1);
        if (temp <= w - 25) return cool;
        if (temp <= w - 10) return Mix(cool, ok, (temp - (w - 25)) / 15);
        if (temp <= w) return Mix(ok, warm, (temp - (w - 10)) / 10);
        if (temp <= h) return Mix(warm, hot, (temp - w) / (h - w));
        return hot;
    }

    (double Scale, double X, double Y) Fit()
    {
        double s = Math.Min(ActualWidth / W, ActualHeight / H);
        return (s, (ActualWidth - W * s) / 2, (ActualHeight - H * s) / 2);
    }
    Rect Map(Rect r) { var (s, x, y) = Fit(); return new(x + r.X * s, y + r.Y * s, r.Width * s, r.Height * s); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = Hit(e.GetPosition(this));
        if (hit != hover)
        {
            bool fanChanged = hover?.Kind is "cooler" or "fan" or "part_fan" || hit?.Kind is "cooler" or "fan" or "part_fan";
            hover = hit;
            if (fanChanged) RebuildRotors();
            InvalidateVisual();
        }
    }
    /// The part under a point; none on an empty map (a lost snapshot), where Map would scale Rect.Empty's infinite size. The board
    /// (the first box) is the background: lighting it up between the parts was distracting (THERM-58).
    internal Box Hit(Point at) => boxes.Skip(1).LastOrDefault(b => Map(b.Area).Contains(at));
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (hover != null)
        {
            bool fanChanged = hover.Kind is "cooler" or "fan" or "part_fan";
            hover = null;
            if (fanChanged) RebuildRotors();
            InvalidateVisual();
        }
    }

    internal static string Describe(Box b) => string.Join(" · ", new[] { b.Name, T(b.Temp), b.Detail }.Where(s => !string.IsNullOrEmpty(s)));

    static void DrawShape(DrawingContext dc, ComponentShapes.Parts shape, Point origin, Brush fill, Pen mainPen, Pen detailPen)
    {
        dc.PushTransform(new TranslateTransform(origin.X, origin.Y));
        if (shape.Body != null && fill != null) dc.DrawGeometry(fill, null, shape.Body);
        if (shape.Outline != null) dc.DrawGeometry(null, mainPen, shape.Outline);
        if (shape.Detail != null) dc.DrawGeometry(null, detailPen, shape.Detail);
        dc.Pop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
#if DEBUG
        OnRenderCountForVerification++;
#endif
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (boxes.Length == 0 || ActualWidth < 200 || ActualHeight < 120) return;
        var (scale, _, _) = Fit();
        var ink = TryFindResource("Palette.E8EEF6") as Brush ?? Brushes.White;
        var muted = TryFindResource("Muted") as Brush ?? Brushes.Gray;
        var mutedColor = Find("Muted", Colors.Gray);
        var surface = Find("Palette.1C2029", Color.FromRgb(0x1C, 0x20, 0x29));
        double font = Math.Clamp(13 * scale * 1.4, 9, 14), big = Math.Clamp(26 * scale * 1.4, 12, 26);

        // The heat glow under the parts, strongest for the hottest.
        foreach (var b in boxes.Skip(1).Where(b => b.Temp != null && b.Kind is not ("cpu_core" or "gpu_memory")))
        {
            var area = Map(b.Area); var c = Heat(b.Temp.Value, b.Limits);
            double f = Math.Clamp((b.Temp.Value - (b.Limits.Warn - 25)) / Math.Max(1, b.Limits.Hot - b.Limits.Warn + 25), 0.15, 1);
            var glow = new RadialGradientBrush(Color.FromArgb((byte)(0xB0 * f), c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B));
            glow.Freeze();
            dc.DrawEllipse(glow, null, new(area.X + area.Width / 2, area.Y + area.Height / 2), area.Width * 0.85 + 30 * scale, area.Height * 0.85 + 30 * scale);
        }
        foreach (var b in boxes)
        {
            var area = Map(b.Area);
            Color edge = b.Temp is { } t ? Heat(t, b.Limits) : b.Kind is "cooler" or "fan" or "part_fan" ? Find("Accent", Colors.SteelBlue) : mutedColor;
            byte fill = b.Kind switch { "board" => 0x14, "cpu_core" or "gpu_memory" => 0x90, _ => 0x40 };
            var brush = new SolidColorBrush(b.Temp != null || b.Kind == "cpu_core" ? Color.FromArgb(fill, edge.R, edge.G, edge.B) : Color.FromArgb(b.Kind == "board" ? (byte)0 : (byte)0x60, surface.R, surface.G, surface.B));
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(b == hover ? (byte)0xFF : b.Kind == "board" ? (byte)0xB0 : (byte)0xE8, edge.R, edge.G, edge.B)), b == hover ? 2.2 : b.Kind == "board" ? 1 : 1.6);
            var detailPen = new Pen(new SolidColorBrush(Color.FromArgb(b == hover ? (byte)0xE0 : (byte)0xA0, edge.R, edge.G, edge.B)), b == hover ? 1.4 : 1.1);
            if (b.Kind is "cooler" or "fan" or "part_fan")
            {
                var centre = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
                if (b.Kind != "part_fan") DrawShape(dc, ComponentShapes.FanFrame(area.Size), area.TopLeft, brush, pen, detailPen);
                if (b.Kind == "part_fan")
                {
                    // The speed centred under the fan; the name shows on hover.
                    if (b.Detail != null) Text(dc, b.Detail, new(centre.X, area.Bottom + 4 * scale), muted, font * 0.9, centred: true, width: 140 * scale);
                    continue;
                }
                double labelWidth = (FansArea.Width / Math.Max(1, boxes.Count(x => x.Kind is "cooler" or "fan")) - 6) * scale;
                Text(dc, b.Name, new(centre.X, area.Bottom + 4), ink, font, centred: true, width: labelWidth);
                if (b.Detail != null) Text(dc, b.Detail, new(centre.X, area.Bottom + 6 + font * 1.3), muted, font * 0.9, centred: true, width: labelWidth);
                continue;
            }
            switch (b.Kind)
            {
                case "board":
                    dc.DrawRoundedRectangle(brush, pen, area, 18 * scale, 18 * scale);
                    Text(dc, b.Temp is { } bt ? "Board " + T(bt) : "Board", new(area.X + 16 * scale, area.Y + 12 * scale), muted, font);
                    break;
                case "cpu":
                    DrawShape(dc, ComponentShapes.CpuPackage(area.Size), area.TopLeft, brush, pen, detailPen);
                    double padX = area.Width * 0.10, padY = area.Height * 0.09;
                    Text(dc, b.Name, new(area.X + padX, area.Y + padY), ink, font);
                    Text(dc, T(b.Temp) ?? "--°C", new(area.X + padX, area.Y + padY + font * 1.4), ink, big);
                    if (b.Detail != null) Text(dc, b.Detail, new(area.X + padX, area.Y + padY + 4 * scale + font * 1.4 + big * 1.3), muted, font * 0.9, width: area.Width * 0.80);
                    break;
                case "gpu":
                    DrawShape(dc, ComponentShapes.GpuBoard(area.Size), area.TopLeft, brush, pen, detailPen);
                    Text(dc, b.Name, new(area.X + 16 * scale, area.Y + 12 * scale), ink, font);
                    Text(dc, T(b.Temp) ?? "--°C", new(area.X + 16 * scale, area.Y + 12 * scale + font * 1.4), ink, big);
                    if (b.Detail != null) Text(dc, b.Detail, new(area.X + 16 * scale, area.Y + 16 * scale + font * 1.4 + big * 1.3), muted, font * 0.9, width: (PartFanArea("GPU fan").Value.X - b.Area.X - 22) * scale);
                    break;
                case "cpu_core":
                    dc.DrawRoundedRectangle(brush, pen, area, 4 * scale, 4 * scale);
                    if (area.Width > 34 && area.Height > 20) Text(dc, T(b.Temp), new(area.X + area.Width / 2, area.Y + area.Height / 2 - font * 0.6), ink, font * 0.9, centred: true, width: area.Width);
                    break;
                case "memory":
                    DrawShape(dc, ComponentShapes.Dimm(area.Size), area.TopLeft, brush, pen, detailPen);
                    if (b == boxes.First(x => x.Kind == "memory"))
                    {
                        Text(dc, "Memory", new(area.X, area.Y - font * 1.6), ink, font);
                        if (b.Detail != null) Text(dc, b.Detail, new(area.X, Map(new Rect(0, 360, 0, 0)).Y), muted, font * 0.9, width: 200 * scale);
                    }
                    if (b.Temp != null) Text(dc, T(b.Temp), new(area.X + area.Width / 2, area.Y + area.Height / 2 - font * 0.6), ink, font * 0.85, centred: true, width: area.Width + 20);
                    break;
                case "storage":
                    string driveTemp = T(b.Temp) ?? "--°C";
                    double tempX = area.Right - 12 * scale - Measure(driveTemp, font);
                    bool usb = b.Bus == "usb";
                    double leftPad = usb ? area.Width * 0.16 : 16 * scale;
                    double rightLimit = usb ? tempX - 10 * scale - Measure("USB", font * 0.85) - 8 * scale : tempX - 8 * scale;
                    double chipsLeft = area.Width * 0.48, chipsRight = area.Width * 0.81;
                    bool showChips = b.Bus is not ("usb" or "sata") && leftPad + Measure(b.Name, font) + 8 * scale < chipsLeft && area.X + chipsRight + 6 * scale < tempX;
                    DrawShape(dc, ComponentShapes.Get(ComponentShapes.DriveShape(b.Bus, showChips), area.Size), area.TopLeft, brush, pen, detailPen);
                    double nameWidth = showChips ? Math.Max(10, chipsLeft - leftPad - 6 * scale) : Math.Max(10, rightLimit - (area.X + leftPad));
                    Text(dc, b.Name, new(area.X + leftPad, area.Y + area.Height / 2 - font * 0.65), ink, font, width: nameWidth);
                    Text(dc, driveTemp, new(tempX, area.Y + area.Height / 2 - font * 0.65), ink, font);
                    if (usb) Text(dc, "USB", new(tempX - 10 * scale - Measure("USB", font * 0.85), area.Y + area.Height / 2 - font * 0.55), muted, font * 0.85);
                    break;
                case "gpu_memory":
                    DrawShape(dc, ComponentShapes.Chip(area.Size), area.TopLeft, brush, pen, detailPen);
                    break;
            }
        }
        if (boxes.FirstOrDefault(b => b.Kind == "storage") is { } first) Text(dc, "Drives", new(Map(first.Area).X, Map(first.Area).Y - font * 1.6), ink, font);
        if (boxes.Any(b => b.Kind is "cooler" or "fan")) Text(dc, "Fans", new(Map(FansArea).X, Map(FansArea).Y - font * 1.6), ink, font);
        // The scale at the top right; the hovered part's values at the top centre.
        var board = Map(boxes[0].Area);
        // Kept inside the board: the Hot label ends 16 px (scaled) before the board's right edge.
        double lw = 120 * scale, lx = board.Right - 16 * scale - Measure("Hot", font * 0.9) - 6 - lw, ly = board.Y + 14 * scale;
        var legend = new LinearGradientBrush(new GradientStopCollection
        {
            new(Find("Accent", Colors.SteelBlue), 0), new(Find("NetworkAllowed", Colors.SeaGreen), 0.4), new(Find("TransferWarn", Colors.Orange), 0.7), new(Find("RiskHigh", Colors.IndianRed), 1),
        }, 0);
        dc.DrawRoundedRectangle(legend, null, new Rect(lx, ly, lw, 6), 3, 3);
        Text(dc, "Cool", new(lx - Measure("Cool", font * 0.9) - 6, ly - font * 0.45), muted, font * 0.9);
        Text(dc, "Hot", new(lx + lw + 6, ly - font * 0.45), muted, font * 0.9);
        LegendBounds = new Rect(lx - Measure("Cool", font * 0.9) - 6, ly - font * 0.45, lw + Measure("Cool", font * 0.9) + Measure("Hot", font * 0.9) + 12, font * 1.4);
        BoardBounds = board;
        if (hover != null) { string head = Describe(hover); Text(dc, head, new(board.X + board.Width / 2, board.Y + 10 * scale), ink, font, centred: true, width: board.Width * 0.5); }
    }

    double Measure(string text, double size) => text == null ? 0 : NetworkChart.MeasureText(this, text, size);

    void Text(DrawingContext dc, string text, Point at, Brush brush, double size, bool centred = false, double width = 0)
    {
        if (string.IsNullOrEmpty(text)) return;
        var f = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        if (width > 0) f.MaxTextWidth = Math.Max(10, width);
        dc.DrawText(f, centred ? new(at.X - Math.Min(f.Width, width > 0 ? width : f.Width) / 2, at.Y) : at);
    }

#if DEBUG
    internal Func<bool> AnimationsEnabledForVerification { get; set; }
    internal bool IsAnimatingForVerification => animating;
    internal int OnRenderCountForVerification { get; private set; }
    internal int RotorCountForVerification => rotors.Count;
    internal double RotorAngleForVerification(string key) => rotorAngles.GetValueOrDefault(key);
    internal void StepRotorsForVerification(double seconds) { if (animating) AdvanceRotors(seconds); }
    internal void RefreshAnimationForVerification() => UpdateAnimation();
#endif
}

/// The Components tab: the map, read once a second while shown.
internal sealed class ComponentsView : Grid
{
    readonly ComponentsMap map = new();
    readonly WrapPanel chips = new() { Margin = new(0, 2, 0, 6) };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Func<CoolerSnapshot> thrm;
    bool busy;

    internal ComponentsView(Func<CoolerSnapshot> thrmCooler = null)
    {
        thrm = thrmCooler;
        RowDefinitions.Add(new() { Height = GridLength.Auto }); RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        AutomationProperties.SetName(chips, "Components state"); Children.Add(chips);
        map.ToolTip = "Point at a part for its values. The colours follow each part's warm and hot limits; the CPU and GPU use the Thermals settings. Drives show their own internal sensor, which runs much hotter than the case you touch.";
        SetRow(map, 1); Children.Add(map);
        timer.Tick += (_, _) => _ = RefreshAsync();
        IsVisibleChanged += (_, _) => { if (IsVisible) { timer.Start(); _ = RefreshAsync(); } else timer.Stop(); };
    }

    internal async Task RefreshAsync()
    {
        if (busy) return;
        busy = true;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            HardwareSnapshot now;
            try { now = await HardwareClient.SnapshotAsync(cancel.Token); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { now = null; }
            chips.Children.Clear();
            if (now == null) chips.Children.Add(PerformanceDetailBar.Chip("Hardware service not running", "RiskHigh"));
            else if (now.Stale) chips.Children.Add(PerformanceDetailBar.Chip("Reading is stale", "RiskHigh"));
            map.Set(now, now is { Stale: false, Cooler: { } own } ? own : thrm?.Invoke());
        }
        finally { busy = false; }
    }

#if DEBUG
    internal ComponentsMap MapForVerification => map;
#endif
}
