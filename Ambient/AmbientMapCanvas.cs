// AMB-26 (docs/AMBILIGHT.md), AMB-39, AMB-40 (docs/AMBILIGHT-PARITY.md): the picture the engine sees with the lights' areas over it, and the mouse and keys that move them.
// The gestures are those of MapCanvas in https://github.com/Darkaxt/OpenRGB-Ambient at 2fb7f47; the look is Pathweft's.
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer.Ambient;

internal enum MapShown { Picked, Groups, All, Nothing }

internal sealed class AmbientMapCanvas : FrameworkElement
{
    const double Grip = 8, TurnAway = 30, TurnSize = 12;
    static readonly Typeface Font = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Typeface Symbols = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    readonly AmbientMap map;
    readonly bool look; // AMB-65: nothing is picked or moved in it, and a click on a light says which
    double Pad => look ? 1 : 12;
    int pressedOn = -1;
    ImageSource picture;
    Color[][] colours = [];
    MapArea[][] used = [];
    bool[] online = [], away = [];
    MapShown shown = MapShown.Picked;
    bool grid;
    double zoom = 1;
    Vector pan;
    Point from;      // where the drag began, in the picture
    Point panFrom;
    MapSide sides;
    bool dragging, panning, middling;
    Point pressed; // on the screen
    bool moved, fresh; // fresh: this press has picked what it is on
    bool withColours = true;
    double reach;
    Point? middle, middleBefore;
    (int Light, int Led)? over;
    int pickedCount;
    readonly List<(string Text, Rect At)> drawnLabels = [];
#if DEBUG
    internal IReadOnlyList<(string Text, Rect At)> LabelsForVerification => drawnLabels;
#endif

    /// look: only to look at, with every light that is connected, or with Shown Nothing the bare picture.
    internal AmbientMapCanvas(AmbientMap map, bool look = false)
    {
        (this.map, this.look) = (map, look);
        if (look) shown = MapShown.All;
        map.Edited += InvalidateVisual;
        Focusable = !look;
        ClipToBounds = true;
        MinHeight = look ? 120 : 200; // to look at, it is rather small than cut off
        AutomationProperties.SetName(this, look ? "Picture of the screen" : "Light map");
    }

    /// Told when a turned light would not fit into the picture.
    internal event Action TurnRefused;
    /// The middle of the turning effect was put somewhere else.
    internal event Action<Point> MiddleSet;
    /// The light that was clicked, where it is only to look at.
    internal event Action<string> Clicked;

    internal MapShown Shown { get => shown; set { shown = value; if (look) over = null; InvalidateVisual(); } }
    internal bool ShowGrid { get => grid; set { grid = value; InvalidateVisual(); } }
    /// The lights' own colours over the picture.
    internal bool Colours { get => withColours; set { withColours = value; InvalidateVisual(); } }
    /// How far the blur reaches around what is picked, as a share of the picture's height.
    internal double Reach { get => reach; set { if (reach != value) { reach = value; InvalidateVisual(); } } }
    /// Null: the effect that is chosen has no middle.
    internal Point? Middle { get => middle; set { if (!middling && middle != value) { middle = value; InvalidateVisual(); } } }
    internal double Zoom => zoom;
    /// How many lines of the grid stand in the picture, one way.
    internal int GridLines { get; private set; }
    /// What the pointer is over.
    internal string Over => over is { } o ? Called(o.Light, o.Led) : null;

    internal bool HasPicture => picture != null;
    double drawnFor;

    internal void SetPicture(ImageSource next)
    {
        picture = next;
        if (next is { Width: > 0, Height: > 0 }) map.Aspect = next.Width / next.Height;
        if (look && drawnFor != map.Aspect) { drawnFor = map.Aspect; InvalidateMeasure(); }
        InvalidateVisual();
    }

    /// What the lights show, the areas the engine really looks at (black bars and depth), which lights are there, and which are said not to be connected.
    internal void SetLive(Color[][] shows, MapArea[][] looksAt, bool[] there, bool[] gone = null)
    {
        (colours, used, online, away) = (shows, looksAt, there, gone ?? [.. there.Select(t => !t)]);
        InvalidateVisual();
    }

    internal void Fit() { (zoom, pan) = (1, default); InvalidateVisual(); }

    internal void ZoomBy(double factor, Point? at = null)
    {
        double next = Math.Clamp(zoom * factor, 1, 8);
        var anchor = (at ?? new Point(ActualWidth / 2, ActualHeight / 2)) - new Point(ActualWidth / 2, ActualHeight / 2);
        pan = next == 1 ? default : anchor - (anchor - pan) * (next / zoom);
        zoom = next;
        InvalidateVisual();
    }

    // ---- places

    internal Rect Picture
    {
        get
        {
            double width = Math.Max(1, ActualWidth - 2 * Pad), height = width / map.Aspect, most = Math.Max(1, ActualHeight - 2 * Pad);
            if (height > most) (width, height) = (most * map.Aspect, most);
            width *= zoom; height *= zoom;
            return new((ActualWidth - width) / 2 + pan.X, (ActualHeight - height) / 2 + pan.Y, width, height);
        }
    }

    static Point On(Rect picture, Point p) => new(picture.X + p.X * picture.Width, picture.Y + p.Y * picture.Height);

    static Rect On(Rect picture, MapArea a) =>
        new(picture.X + a.Left * picture.Width, picture.Y + a.Top * picture.Height, a.Width * picture.Width, a.Height * picture.Height);

    static Point In(Rect picture, Point p) => new((p.X - picture.X) / picture.Width, (p.Y - picture.Y) / picture.Height);

    string Called(int light, int led)
    {
        if (light >= map.Lights.Count || led >= map.Lights[light].Areas.Length) return null;
        var of = map.Lights[light];
        if (look) return of.Name;
        int group = map.GroupOf(light, led);
        string groupName = group >= 0 && of.Groups[group].Name is { Length: > 0 } g && (of.Groups.Length > 1 || g != of.Name) ? ", " + g : "";
        return of.Name + groupName + $", LED {led + 1}" + (led < of.Leds.Length && of.Leds[led] is { Length: > 0 } name ? ": " + name : "")
            + (light < away.Length && away[light] ? " (not connected)" : "");
    }

    bool Online(int light) => light >= online.Length || online[light];

    bool IsShown(int light, int led) => look ? shown != MapShown.Nothing && Online(light) : shown switch
    {
        MapShown.All => true,
        MapShown.Nothing => false,
        MapShown.Picked => map.Picked.Any(p => p.Light == light),
        _ => map.IsPicked(light, led),
    };

    /// Which way the light's own top points, in quarters to the right.
    int Direction()
    {
        for (int light = 0; light < map.Lights.Count; light++)
            for (int led = 0; led < map.Lights[light].Areas.Length; led++)
                if (map.IsPicked(light, led)) return map.Lights[light].Turns[led];
        return 0;
    }

    static readonly Vector[] Ways = [new(0, -1), new(1, 0), new(0, 1), new(-1, 0)];

    Point TurnGrip(Rect box)
    {
        var way = Ways[Direction()];
        var at = new Point(box.X + box.Width / 2, box.Y + box.Height / 2) + new Vector(way.X * (box.Width / 2 + TurnAway), way.Y * (box.Height / 2 + TurnAway));
        return new(Math.Clamp(at.X, TurnSize + 2, Math.Max(TurnSize + 2, ActualWidth - TurnSize - 2)), Math.Clamp(at.Y, TurnSize + 2, Math.Max(TurnSize + 2, ActualHeight - TurnSize - 2)));
    }

    static MapSide SidesAt(Rect box, Point p)
    {
        if (!Rect.Inflate(box, Grip, Grip).Contains(p)) return MapSide.None;
        var side = MapSide.None;
        // a small area is moved from its middle, whatever its size
        double gx = Math.Min(Grip, box.Width / 4 + 2), gy = Math.Min(Grip, box.Height / 4 + 2);
        if (p.X <= box.Left + gx) side |= MapSide.Left; else if (p.X >= box.Right - gx) side |= MapSide.Right;
        if (p.Y <= box.Top + gy) side |= MapSide.Top; else if (p.Y >= box.Bottom - gy) side |= MapSide.Bottom;
        return side;
    }

    // ---- drawing

    protected override Size MeasureOverride(Size room)
    {
        double width = double.IsInfinity(room.Width) ? 640 : room.Width, height = (width - 2 * Pad) / map.Aspect + 2 * Pad;
        return new(width, double.IsInfinity(room.Height) ? height : Math.Min(height, room.Height));
    }

    Brush Look(string key, Color otherwise) => TryFindResource(key) as Brush ?? new SolidColorBrush(otherwise);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var place = Picture;
        var edge = new Pen(Look("Palette.14FFFFFF", Colors.Gray), 1);
        if (picture != null) dc.DrawImage(picture, place);
        dc.DrawRectangle(picture == null ? Look("Palette.08FFFFFF", Colors.DimGray) : null, edge, place);
        dc.PushClip(new RectangleGeometry(place));
        GridLines = 0;
        if (grid) DrawGrid(dc, place);
        pickedCount = map.Areas().Length;
        drawnLabels.Clear();
        var accent = Look("Accent", Colors.SteelBlue);
        bool Picked(int light, int led) => look ? over?.Light == light : map.IsPicked(light, led);
        // what is picked lies over the others
        foreach (bool picked in new[] { false, true })
            for (int light = 0; light < map.Lights.Count; light++)
                for (int led = 0; led < map.Lights[light].Areas.Length; led++)
                    if (Picked(light, led) == picked && IsShown(light, led)) DrawLed(dc, place, light, led, picked, accent);
        dc.Pop();
        if (look)
        {
            if (over is { } on && Called(on.Light, on.Led) is { } called) DrawOver(dc, On(place, map.Lights[on.Light].Areas[on.Led]), called);
            return;
        }
        if (pickedCount <= 24)
            for (int light = 0; light < map.Lights.Count; light++)
                for (int led = 0; led < map.Lights[light].Areas.Length; led++)
                    if (map.IsPicked(light, led) && IsShown(light, led)) DrawNumber(dc, led, On(place, map.Lights[light].Areas[led]));
        if (shown != MapShown.Nothing && map.Box is { } box) DrawBox(dc, place, On(place, box), accent);
        if (middle is { } centre) DrawMiddle(dc, On(place, centre), accent);
        if (over is { } o && Called(o.Light, o.Led) is { } name) DrawOver(dc, On(place, map.Lights[o.Light].Areas[o.Led]), name);
        if (IsKeyboardFocused) dc.DrawRectangle(null, new Pen(accent, 1), new Rect(0.5, 0.5, Math.Max(0, ActualWidth - 1), Math.Max(0, ActualHeight - 1)));
    }

    FormattedText Words(string text, double size, Brush brush, Typeface face = null)
        => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face ?? Font, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// White with a dark edge, to be read on every picture.
    void Label(DrawingContext dc, string text, Point at)
    {
        var words = Words(text, 11, Brushes.White);
        at = new(Math.Clamp(at.X, 2, Math.Max(2, ActualWidth - words.Width - 2)), Math.Clamp(at.Y, 2, Math.Max(2, ActualHeight - words.Height - 2)));
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)), 3) { LineJoin = PenLineJoin.Round }, words.BuildGeometry(at));
        dc.DrawText(words, at);
    }

    void DrawOver(DrawingContext dc, Rect box, string name)
    {
        var words = Words(name, 12, Look("Palette.E8EEF6", Colors.White));
        double width = words.Width + 16, height = words.Height + 8;
        // over the LED, or under it where there is no room
        double y = box.Top - height - 6 >= 2 ? box.Top - height - 6 : box.Bottom + 6;
        var card = new Rect(Math.Clamp(box.X + box.Width / 2 - width / 2, 2, Math.Max(2, ActualWidth - width - 2)), Math.Clamp(y, 2, Math.Max(2, ActualHeight - height - 2)), width, height);
        dc.DrawRoundedRectangle(Look("Palette.1C2029", Color.FromRgb(0x23, 0x29, 0x36)), new Pen(Look("Palette.2EFFFFFF", Colors.Gray), 1), card, 5, 5);
        dc.DrawText(words, new(card.X + 8, card.Y + 4));
    }

    /// A cross in a ring: the point the turning effect goes around.
    static void DrawMiddle(DrawingContext dc, Point at, Brush accent)
    {
        foreach (var pen in new[] { new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)), 4), new Pen(Brushes.White, 1.5) })
        {
            dc.DrawLine(pen, at - new Vector(13, 0), at + new Vector(13, 0));
            dc.DrawLine(pen, at - new Vector(0, 13), at + new Vector(0, 13));
            dc.DrawEllipse(null, pen, at, 7, 7);
        }
        dc.DrawEllipse(accent, null, at, 3, 3);
    }

    /// Every line that Snap uses. The closer they are, the fainter, so that the picture is still seen; every tenth stays as it is.
    void DrawGrid(DrawingContext dc, Rect place)
    {
        double each = map.Grid;
        double apart = each * Math.Min(place.Width, place.Height);
        byte faint = (byte)Math.Clamp(apart / 12 * 0x60, 0x18, 0x60);
        static Pen Line(byte strength, byte shade) { var pen = new Pen(new SolidColorBrush(Color.FromArgb(strength, shade, shade, shade)), 1); pen.Freeze(); return pen; }
        Pen dim = Line(faint, 0), pale = Line(faint, 255), dark = Line(0x60, 0), light = Line(0x60, 255);
        for (int i = 1; i * each < 0.9999; i++)
        {
            double x = Math.Round(place.X + place.Width * i * each) + 0.5, y = Math.Round(place.Y + place.Height * i * each) + 0.5;
            // a dark and a light line beside each other are seen on every picture; closer than that they take turns
            var (first, second) = i % 10 == 0 ? (dark, light) : (dim, pale);
            if (apart < 4) (first, second) = (i % 2 == 0 ? first : second, null);
            GridLines++;
            dc.DrawLine(first, new(x, place.Top), new(x, place.Bottom)); dc.DrawLine(first, new(place.Left, y), new(place.Right, y));
            if (second == null) continue;
            dc.DrawLine(second, new(x + 1, place.Top), new(x + 1, place.Bottom)); dc.DrawLine(second, new(place.Left, y + 1), new(place.Right, y + 1));
        }
    }

    void DrawLed(DrawingContext dc, Rect place, int light, int led, bool picked, Brush accent)
    {
        var of = map.Lights[light];
        var box = On(place, of.Areas[led]);
        var muted = Look("Muted", Colors.Gray);
        if (!Online(light))
        {
            var away = picked ? 0.8 : 0.4;
            dc.PushOpacity(away);
            dc.DrawRectangle(null, new Pen(muted, 1) { DashStyle = DashStyles.Dot }, box);
            dc.Pop();
            return;
        }
        int group = map.GroupOf(light, led);
        bool on = of.Enabled && (group < 0 || of.Groups[group].Enabled);
        // the colours belong to the place the light has until the map is saved
        if (withColours && on && !map.IsMoved(light, led) && light < colours.Length && led < colours[light].Length)
        {
            dc.PushOpacity(look || picked ? 0.8 : 0.55);
            dc.DrawRectangle(new SolidColorBrush(colours[light][led]), null, box);
            dc.Pop();
        }
        dc.DrawRectangle(null, new Pen(Brushes.Black, picked ? 3 : 2) { Brush = new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)) }, box);
        dc.DrawRectangle(null, new Pen(picked ? accent : muted, picked ? 1.5 : 1), box);
        if (!picked || look) return;
        if (light < used.Length && led < used[light].Length && used[light][led] != of.Areas[led] && !map.Changed)
            dc.DrawRectangle(null, new Pen(Brushes.White, 1) { DashStyle = DashStyles.Dash }, On(place, used[light][led]));
    }

    void DrawNumber(DrawingContext dc, int led, Rect box)
    {
        string text = (led + 1).ToString(CultureInfo.CurrentCulture);
        var number = Words(text, 11, Brushes.White);
        if (box.Width >= Math.Max(18, number.Width + 4) && box.Height >= Math.Max(14, number.Height + 2))
        {
            var at = new Point(box.X + (box.Width - number.Width) / 2, box.Y + (box.Height - number.Height) / 2);
            drawnLabels.Add((text, new(at, new Size(number.Width, number.Height))));
            Label(dc, text, at);
            return;
        }
        double gap = 3, maxX = Math.Max(2, ActualWidth - number.Width - 2), maxY = Math.Max(2, ActualHeight - number.Height - 2);
        Point[] candidates =
        [
            new(box.X + (box.Width - number.Width) / 2, box.Top - number.Height - gap),
            new(box.X + (box.Width - number.Width) / 2, box.Bottom + gap),
            new(box.Right + gap, box.Y + (box.Height - number.Height) / 2),
            new(box.Left - number.Width - gap, box.Y + (box.Height - number.Height) / 2),
        ];
        foreach (var c in candidates)
        {
            var at = new Point(Math.Clamp(c.X, 2, maxX), Math.Clamp(c.Y, 2, maxY));
            var rect = new Rect(at, new Size(number.Width, number.Height));
            if (drawnLabels.Any(l => l.At.IntersectsWith(rect))) continue;
            drawnLabels.Add((text, rect));
            Label(dc, text, at);
            return;
        }
    }

    void DrawBox(DrawingContext dc, Rect place, Rect box, Brush accent)
    {
        if (reach > 0)
        {
            var around = Rect.Intersect(Rect.Inflate(box, reach * place.Height, reach * place.Height), place);
            if (!around.IsEmpty)
            {
                dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), 2.5), around);
                dc.DrawRectangle(null, new Pen(Brushes.White, 1) { DashStyle = DashStyles.Dash }, around);
            }
        }
        dc.DrawRectangle(null, new Pen(accent, 1.5), box);
        var ring = new Pen(Look("Palette.E8EEF6", Colors.White), 1);
        foreach (double x in new[] { box.Left, box.Left + box.Width / 2, box.Right })
            foreach (double y in new[] { box.Top, box.Top + box.Height / 2, box.Bottom })
                if (x != box.Left + box.Width / 2 || y != box.Top + box.Height / 2) dc.DrawEllipse(accent, ring, new(x, y), 4, 4);
        DrawOrder(dc);
        var turn = TurnGrip(box);
        // the light's own upper side: a thick line at it, and the word beside the handle that stands on it
        var way = Ways[Direction()];
        var top = new Point(box.X + box.Width / 2 + way.X * box.Width / 2, box.Y + box.Height / 2 + way.Y * box.Height / 2);
        var along = new Vector(-way.Y, way.X) * Math.Min(18, Math.Abs(way.X) > 0 ? box.Height / 3 : box.Width / 3);
        dc.DrawLine(new Pen(accent, 4), top - along, top + along);
        dc.DrawLine(new Pen(accent, 1), top, turn);
        double wide = Words("Top", 11, Brushes.White).Width;
        Label(dc, "Top", new(turn.X + TurnSize + 5 + wide <= ActualWidth ? turn.X + TurnSize + 5 : turn.X - TurnSize - 5 - wide, turn.Y - 8));
        dc.DrawEllipse(Look("CardBackground", Color.FromRgb(0x23, 0x29, 0x36)), new Pen(accent, 1.5), turn, TurnSize, TurnSize);
        var arrow = new FormattedText("\uE7AD", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Symbols, 12, Look("Palette.E8EEF6", Colors.White), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(arrow, new(turn.X - arrow.Width / 2, turn.Y - arrow.Height / 2));
    }

    /// From the first LED towards the last: which end of a strip is which.
    void DrawOrder(DrawingContext dc)
    {
        if (!map.IsOneRow || map.Numbers is not { } numbers || map.Areas() is not { Length: > 1 } areas) return;
        var place = Picture;
        Point Middle(MapArea a) { var r = On(place, a); return new(r.X + r.Width / 2, r.Y + r.Height / 2); }
        Point first = Middle(areas[0]), last = Middle(areas[^1]);
        var way = last - first;
        dc.DrawEllipse(Brushes.White, new Pen(Brushes.Black, 1), first, 3.5, 3.5);
        dc.DrawEllipse(null, new Pen(Brushes.Black, 4), last, 4, 4);
        dc.DrawEllipse(null, new Pen(Brushes.White, 2), last, 4, 4);
        // without a number on each LED the ends have theirs
        if (pickedCount > 24)
        {
            Label(dc, (numbers.First + 1).ToString(CultureInfo.CurrentCulture), first + new Vector(5, -18));
            Label(dc, (numbers.Last + 1).ToString(CultureInfo.CurrentCulture), last + new Vector(5, 4));
        }
        // rows and columns, as on a keyboard, have no one way: each row begins anew
        if (way.Length < 16 || Enumerable.Range(1, areas.Length - 1).Any(i => Middle(areas[i]) - Middle(areas[i - 1]) is { Length: > 0.01 } on && on * way <= 0)) return;
        way.Normalize();
        var tip = first + way * 30;
        var across = new Vector(-way.Y, way.X);
        foreach (var pen in new[] { new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)), 4), new Pen(Brushes.White, 1.5) })
        {
            dc.DrawLine(pen, first, tip);
            dc.DrawLine(pen, tip, tip - way * 7 + across * 4);
            dc.DrawLine(pen, tip, tip - way * 7 - across * 4);
        }
    }

    // ---- mouse and keys

    int LightAt(Point p) => In(Picture, p) is var at && map.At(at.X, at.Y, IsShown) is { } hit ? hit.Light : -1;

    internal void Press(Point p, ModifierKeys keys)
    {
        if (look) { pressedOn = LightAt(p); return; }
        Focus();
        var place = Picture;
        (pressed, moved, fresh) = (p, false, false);
        if (middle is { } centre && (p - On(place, centre)).Length <= 12) { (middling, middleBefore) = (true, middle); return; }
        if (shown == MapShown.Nothing) return; // what is not seen is not moved
        var box = map.Box is { } b ? On(place, b) : Rect.Empty;
        if (!box.IsEmpty && (p - TurnGrip(box)).Length <= TurnSize + 2) { TurnPicked(); return; }
        bool more = (keys & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
        sides = more || box.IsEmpty ? MapSide.None : SidesAt(box, p);
        var at = In(place, p);
        if (sides == MapSide.None && (more || !box.Contains(p)))
        {
            // a light that is away does not get in the way of another at the same place
            if (map.At(at.X, at.Y, (light, led) => IsShown(light, led) && Online(light)) is not { } hit) return;
            int group = map.GroupOf(hit.Light, hit.Led);
            // one LED is picked: another one of its group takes its place
            if (!more && map.Led >= 0 && map.Picked.Contains((hit.Light, map.RowOf(hit.Light, hit.Led)))) map.PickLed(hit.Light, hit.Led);
            else map.Pick(hit.Light, group, more);
            if (more) return;
            fresh = true;
        }
        from = at;
        dragging = true;
        map.BeginDrag();
    }

    internal void MoveTo(Point p)
    {
        if (panning) { pan = p - panFrom; InvalidateVisual(); return; }
        var at = In(Picture, p);
        if (middling) { middle = new(Math.Clamp(at.X, 0, 1), Math.Clamp(at.Y, 0, 1)); InvalidateVisual(); return; }
        if (!dragging)
        {
            var hit = map.At(at.X, at.Y, IsShown);
            Cursor = !look ? CursorAt(p) : hit != null ? Cursors.Hand : Cursors.Arrow;
            PointAt(hit);
            return;
        }
        // a click that trembles moves nothing
        if (!moved && (p - pressed).Length < 3) return;
        moved = true;
        PointAt(null);
        map.Drag(sides, at.X - from.X, at.Y - from.Y);
    }

    void PointAt((int, int)? next)
    {
        if (next == over) return;
        over = next;
        InvalidateVisual();
    }

    internal void Release(bool cancel = false)
    {
        panning = false;
        if (middling)
        {
            middling = false;
            if (cancel) { middle = middleBefore; InvalidateVisual(); }
            else if (middle is { } put && put != middleBefore) MiddleSet?.Invoke(put);
        }
        if (!dragging) return;
        dragging = false;
        map.EndDrag(cancel);
        if (!cancel && !moved && !fresh) PickInside();
    }

    /// The button is let go where only looking is: a light it was also pressed on was clicked.
    internal void Let(Point p)
    {
        int light = LightAt(p);
        if (light >= 0 && light == pressedOn) Clicked?.Invoke(map.Lights[light].Id);
        pressedOn = -1;
    }

    /// AMB-39: a click into what is picked goes on to the group under it, then to the LED, and from the LED back to its group.
    void PickInside()
    {
        if (map.At(from.X, from.Y, map.IsPicked) is not { } hit) return;
        int group = map.GroupOf(hit.Light, hit.Led);
        if (map.Led < 0 && map.One is { Group: >= 0 }) map.PickLed(hit.Light, hit.Led);
        else map.Pick(hit.Light, group);
    }

    Cursor CursorAt(Point p)
    {
        if (middle is { } centre && (p - On(Picture, centre)).Length <= 12) return Cursors.Cross;
        if (shown == MapShown.Nothing || map.Box is not { } b) return Cursors.Arrow;
        var box = On(Picture, b);
        if ((p - TurnGrip(box)).Length <= TurnSize + 2) return Cursors.Hand;
        return SidesAt(box, p) switch
        {
            MapSide.Left or MapSide.Right => Cursors.SizeWE,
            MapSide.Top or MapSide.Bottom => Cursors.SizeNS,
            MapSide.Left | MapSide.Top or MapSide.Right | MapSide.Bottom => Cursors.SizeNWSE,
            MapSide.None => box.Contains(p) ? Cursors.SizeAll : Cursors.Arrow,
            _ => Cursors.SizeNESW,
        };
    }

    internal void TurnPicked() { if (!map.Turn()) TurnRefused?.Invoke(); }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (look && e.ChangedButton != MouseButton.Left) return;
        if (e.ChangedButton == MouseButton.Middle) { panning = true; panFrom = e.GetPosition(this) - pan; CaptureMouse(); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.Left)
        {
            Press(e.GetPosition(this), Keyboard.Modifiers);
            if (dragging || middling) CaptureMouse();
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); MoveTo(e.GetPosition(this)); }

    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); PointAt(null); pressedOn = -1; }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;
        if (look) { if (e.ChangedButton == MouseButton.Left) Let(e.GetPosition(this)); return; }
        Release();
        ReleaseMouseCapture();
    }

    /// Another window took the mouse: what was dragged stays where it is.
    protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); Release(); }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (look) return; // the page scrolls
        ZoomBy(Math.Pow(1.2, e.Delta / 120.0), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (HandleKey(e.Key, Keyboard.Modifiers)) e.Handled = true; }

    internal bool HandleKey(Key key, ModifierKeys keys)
    {
        if (look || map.Lights.Count == 0) return false;
        bool ctrl = keys.HasFlag(ModifierKeys.Control), shift = keys.HasFlag(ModifierKeys.Shift);
        if (key == Key.Escape)
        {
            if (!dragging && !middling) return false; // Esc leaves the page
            Release(cancel: true);
            ReleaseMouseCapture();
            return true;
        }
        if (ctrl && key == Key.Z) { if (shift) map.Redo(); else map.Undo(); return true; }
        if (ctrl && key == Key.Y) { map.Redo(); return true; }
        if (keys == ModifierKeys.None && key == Key.R) { TurnPicked(); return true; }
        if (ctrl) return false;
        double step = shift ? 0.001 : 0.005;
        switch (key)
        {
            case Key.Left: map.Nudge(-step, 0); return true;
            case Key.Right: map.Nudge(step, 0); return true;
            case Key.Up: map.Nudge(0, -step); return true;
            case Key.Down: map.Nudge(0, step); return true;
            default: return false;
        }
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); InvalidateVisual(); }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); InvalidateVisual(); }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer(AmbientMapCanvas owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetNameCore() => owner.look ? AutomationProperties.GetName(owner) :
            $"Light map: {owner.map.Lights.Count} lights, {string.Join(", ", owner.map.Picked.Select(p => owner.map.Lights[p.Light].Name).Distinct())} selected";
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
    }
}
