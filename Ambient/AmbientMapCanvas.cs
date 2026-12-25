// AMB-26 (docs/AMBILIGHT.md): the picture the engine sees with the lights' areas over it, and the mouse and keys that move them.
// The gestures are those of MapCanvas in https://github.com/Darkaxt/OpenRGB-Ambient at 2fb7f47; the look is Pathweft's.
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer.Ambient;

internal enum MapShown { Picked, Groups, All }

internal sealed class AmbientMapCanvas : FrameworkElement
{
    const double Pad = 12, Grip = 8, TurnAway = 30, TurnSize = 12;
    static readonly Typeface Font = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Typeface Symbols = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    readonly AmbientMap map;
    ImageSource picture;
    Color[][] colours = [];
    MapArea[][] used = [];
    bool[] online = [];
    MapShown shown = MapShown.Picked;
    bool grid;
    double zoom = 1;
    Vector pan;
    Point from;      // where the drag began, in the picture
    Point panFrom;
    MapSide sides;
    bool dragging, panning;

    internal AmbientMapCanvas(AmbientMap map)
    {
        this.map = map;
        map.Edited += InvalidateVisual;
        Focusable = true;
        ClipToBounds = true;
        MinHeight = 200;
        AutomationProperties.SetName(this, "Light map");
    }

    /// Told when a turned light would not fit into the picture.
    internal event Action TurnRefused;

    internal MapShown Shown { get => shown; set { shown = value; InvalidateVisual(); } }
    internal bool ShowGrid { get => grid; set { grid = value; InvalidateVisual(); } }
    internal double Zoom => zoom;

    internal void SetPicture(ImageSource next)
    {
        picture = next;
        if (next is { Width: > 0, Height: > 0 }) map.Aspect = next.Width / next.Height;
        InvalidateVisual();
    }

    /// What the lights show, the areas the engine really looks at (black bars and depth), and which lights are there.
    internal void SetLive(Color[][] shows, MapArea[][] looksAt, bool[] there)
    {
        (colours, used, online) = (shows, looksAt, there);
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

    static Rect On(Rect picture, MapArea a) =>
        new(picture.X + a.Left * picture.Width, picture.Y + a.Top * picture.Height, a.Width * picture.Width, a.Height * picture.Height);

    static Point In(Rect picture, Point p) => new((p.X - picture.X) / picture.Width, (p.Y - picture.Y) / picture.Height);

    bool Online(int light) => light >= online.Length || online[light];

    bool IsShown(int light, int led) => shown switch
    {
        MapShown.All => true,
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
        if (grid) DrawGrid(dc, place);
        var accent = Look("Accent", Colors.SteelBlue);
        // what is picked lies over the others
        foreach (bool picked in new[] { false, true })
            for (int light = 0; light < map.Lights.Count; light++)
                for (int led = 0; led < map.Lights[light].Areas.Length; led++)
                    if (map.IsPicked(light, led) == picked && IsShown(light, led)) DrawLed(dc, place, light, led, picked, accent);
        dc.Pop();
        if (map.Box is { } box) DrawBox(dc, On(place, box), accent);
        if (IsKeyboardFocused) dc.DrawRectangle(null, new Pen(accent, 1), new Rect(0.5, 0.5, Math.Max(0, ActualWidth - 1), Math.Max(0, ActualHeight - 1)));
    }

    /// Every tenth of the picture; the areas snap to hundredths.
    static void DrawGrid(DrawingContext dc, Rect place)
    {
        var dark = new Pen(new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0)), 1);
        var light = new Pen(new SolidColorBrush(Color.FromArgb(0x60, 255, 255, 255)), 1);
        for (int i = 1; i < 10; i++)
        {
            double x = Math.Round(place.X + place.Width * i / 10) + 0.5, y = Math.Round(place.Y + place.Height * i / 10) + 0.5;
            // a dark and a light line beside each other are seen on every picture
            dc.DrawLine(dark, new(x, place.Top), new(x, place.Bottom)); dc.DrawLine(light, new(x + 1, place.Top), new(x + 1, place.Bottom));
            dc.DrawLine(dark, new(place.Left, y), new(place.Right, y)); dc.DrawLine(light, new(place.Left, y + 1), new(place.Right, y + 1));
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
        if (on && light < colours.Length && led < colours[light].Length)
        {
            dc.PushOpacity(picked ? 0.8 : 0.55);
            dc.DrawRectangle(new SolidColorBrush(colours[light][led]), null, box);
            dc.Pop();
        }
        dc.DrawRectangle(null, new Pen(Brushes.Black, picked ? 3 : 2) { Brush = new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)) }, box);
        dc.DrawRectangle(null, new Pen(picked ? accent : muted, picked ? 1.5 : 1), box);
        if (!picked) return;
        if (light < used.Length && led < used[light].Length && used[light][led] != of.Areas[led] && !map.Changed)
            dc.DrawRectangle(null, new Pen(Brushes.White, 1) { DashStyle = DashStyles.Dash }, On(place, used[light][led]));
        if (map.Led < 0 && map.Areas().Length > 10 || box.Width < 18 || box.Height < 14) return;
        var number = new FormattedText((led + 1).ToString(CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, 11, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var at = new Point(box.X + (box.Width - number.Width) / 2, box.Y + (box.Height - number.Height) / 2);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)), 3) { LineJoin = PenLineJoin.Round }, number.BuildGeometry(at));
        dc.DrawText(number, at);
    }

    void DrawBox(DrawingContext dc, Rect box, Brush accent)
    {
        dc.DrawRectangle(null, new Pen(accent, 1.5), box);
        var ring = new Pen(Look("Palette.E8EEF6", Colors.White), 1);
        foreach (double x in new[] { box.Left, box.Left + box.Width / 2, box.Right })
            foreach (double y in new[] { box.Top, box.Top + box.Height / 2, box.Bottom })
                if (x != box.Left + box.Width / 2 || y != box.Top + box.Height / 2) dc.DrawEllipse(accent, ring, new(x, y), 4, 4);
        DrawOrder(dc);
        var turn = TurnGrip(box);
        dc.DrawEllipse(Look("CardBackground", Color.FromRgb(0x23, 0x29, 0x36)), new Pen(accent, 1.5), turn, TurnSize, TurnSize);
        var arrow = new FormattedText("\uE7AD", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Symbols, 12, Look("Palette.E8EEF6", Colors.White), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(arrow, new(turn.X - arrow.Width / 2, turn.Y - arrow.Height / 2));
    }

    /// From the first LED towards the last: which end of a strip is which.
    void DrawOrder(DrawingContext dc)
    {
        if (!map.IsOneRow || map.Areas() is not { Length: > 1 and <= 40 } areas) return;
        var place = Picture;
        Point Middle(MapArea a) { var r = On(place, a); return new(r.X + r.Width / 2, r.Y + r.Height / 2); }
        Point first = Middle(areas[0]), last = Middle(areas[^1]);
        var way = last - first;
        if (way.Length < 16) return;
        way.Normalize();
        var tip = first + way * 30;
        var across = new Vector(-way.Y, way.X);
        foreach (var pen in new[] { new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)), 4), new Pen(Brushes.White, 1.5) })
        {
            dc.DrawLine(pen, first, tip);
            dc.DrawLine(pen, tip, tip - way * 7 + across * 4);
            dc.DrawLine(pen, tip, tip - way * 7 - across * 4);
        }
        dc.DrawEllipse(Brushes.White, null, first, 3.5, 3.5);
    }

    // ---- mouse and keys

    internal void Press(Point p, ModifierKeys keys)
    {
        Focus();
        var place = Picture;
        var box = map.Box is { } b ? On(place, b) : Rect.Empty;
        if (!box.IsEmpty && (p - TurnGrip(box)).Length <= TurnSize + 2) { TurnPicked(); return; }
        bool more = (keys & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
        sides = more || box.IsEmpty ? MapSide.None : SidesAt(box, p);
        var at = In(place, p);
        if (sides == MapSide.None && (more || !box.Contains(p)))
        {
            // a light that is away does not get in the way of another at the same place
            if (map.At(at.X, at.Y, (light, led) => IsShown(light, led) && Online(light)) is not { } hit) return;
            map.Pick(hit.Light, map.GroupOf(hit.Light, hit.Led), more);
            if (more) return;
        }
        from = at;
        dragging = true;
        map.BeginDrag();
    }

    internal void MoveTo(Point p)
    {
        if (panning) { pan = p - panFrom; InvalidateVisual(); return; }
        if (!dragging) { Cursor = CursorAt(p); return; }
        var at = In(Picture, p);
        map.Drag(sides, at.X - from.X, at.Y - from.Y);
    }

    internal void Release(bool cancel = false)
    {
        panning = false;
        if (!dragging) return;
        dragging = false;
        map.EndDrag(cancel);
    }

    Cursor CursorAt(Point p)
    {
        if (map.Box is not { } b) return Cursors.Arrow;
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
        if (e.ChangedButton == MouseButton.Middle) { panning = true; panFrom = e.GetPosition(this) - pan; CaptureMouse(); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.Left)
        {
            Press(e.GetPosition(this), Keyboard.Modifiers);
            if (dragging) CaptureMouse();
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); MoveTo(e.GetPosition(this)); }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;
        Release();
        ReleaseMouseCapture();
    }

    /// Another window took the mouse: what was dragged stays where it is.
    protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); Release(); }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        ZoomBy(Math.Pow(1.2, e.Delta / 120.0), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (HandleKey(e.Key, Keyboard.Modifiers)) e.Handled = true; }

    internal bool HandleKey(Key key, ModifierKeys keys)
    {
        if (map.Lights.Count == 0) return false;
        bool ctrl = keys.HasFlag(ModifierKeys.Control), shift = keys.HasFlag(ModifierKeys.Shift);
        if (key == Key.Escape)
        {
            if (!dragging) return false; // Esc leaves the page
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
        protected override string GetNameCore() =>
            $"Light map: {owner.map.Lights.Count} lights, {string.Join(", ", owner.map.Picked.Select(p => owner.map.Lights[p.Light].Name).Distinct())} selected";
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
    }
}
