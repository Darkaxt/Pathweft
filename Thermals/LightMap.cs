// LN-12, LN-16 (docs/LENOVO.md): one-element drawing of a keyboard or Dynamic Lighting device with live colours and selection.
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer.Thermals;

/// Draws light spots scaled to its width, showing live colours and selection, with mouse and keyboard selection.
internal sealed class LightMap : FrameworkElement
{
    const double Pad = 6;
    static readonly Brush DarkText = Freeze(new SolidColorBrush(Color.FromRgb(0x14, 0x17, 0x1E)));
    static readonly Brush LightText = Freeze(new SolidColorBrush(Color.FromRgb(0xF0, 0xF4, 0xFA)));
    static readonly Pen HaloDark = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0xCC, 0x10, 0x13, 0x1A)), 4));
    static readonly Pen FocusPen = Freeze(new Pen(Brushes.White, 1.5) { DashStyle = DashStyles.Dash });
    static readonly Typeface Font = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    readonly HashSet<int> selected = [];
    readonly Dictionary<int, Color> colours = [];
    readonly Dictionary<uint, SolidColorBrush> brushCache = [];
    IReadOnlyList<LightSpot> spots = [];
    double minX, minY, spanW = 1, spanH = 1;
    int focused = -1;
    bool outline;
    bool dragging;
    Point dragStart, dragNow;
    bool dragAdditive;
    HashSet<int> dragBase = [];

    internal IReadOnlySet<int> Selected => selected;
    internal event Action SelectionChanged;

    internal LightMap()
    {
        Focusable = true;
        ClipToBounds = true;
        AutomationProperties.SetName(this, "Light map");
    }

    /// `device`: the device's own rectangle, drawn as its outline when it holds all the lights.
    internal void SetSpots(IReadOnlyList<LightSpot> next, Rect device = default)
    {
        spots = next ?? [];
        if (spots.Count > 0)
        {
            minX = spots.Min(s => s.X);
            minY = spots.Min(s => s.Y);
            double maxX = spots.Max(s => s.X + s.Width);
            double maxY = spots.Max(s => s.Y + s.Height);
            outline = device.Width > 0 && device.Height > 0 && spots.All(s => device.Contains(new Point(s.X + s.Width / 2, s.Y + s.Height / 2)));
            if (outline)
            {
                (minX, minY) = (Math.Min(minX, device.X), Math.Min(minY, device.Y));
                (maxX, maxY) = (Math.Max(maxX, device.Right), Math.Max(maxY, device.Bottom));
            }
            spanW = Math.Max(1, maxX - minX);
            spanH = Math.Max(1, maxY - minY);
        }
        else
        {
            (minX, minY, spanW, spanH, outline) = (0, 0, 1, 1, false);
        }
        var valid = spots.Select(s => s.Id).ToHashSet();
        bool changed = selected.RemoveWhere(id => !valid.Contains(id)) > 0;
        if (focused >= spots.Count) focused = spots.Count - 1;
        InvalidateMeasure();
        InvalidateVisual();
        if (changed) SelectionChanged?.Invoke();
    }

    internal void Select(IEnumerable<int> ids)
    {
        var valid = spots.Select(s => s.Id).ToHashSet();
        selected.Clear();
        if (ids != null) foreach (int id in ids) if (valid.Contains(id)) selected.Add(id);
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    internal void SelectAll()
    {
        selected.Clear();
        foreach (var s in spots) selected.Add(s.Id);
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    internal void SelectNone()
    {
        if (selected.Count == 0) return;
        selected.Clear();
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    internal void SetColours(IReadOnlyDictionary<int, Color> next)
    {
        colours.Clear();
        if (next != null) foreach (var (k, v) in next) colours[k] = v;
        InvalidateVisual();
    }

    double Scale(double width) => Math.Max(0.05, (Math.Max(1, width) - Pad * 2) / spanW);

    Rect SpotRect(LightSpot s, double scale) =>
        new(Pad + (s.X - minX) * scale, Pad + (s.Y - minY) * scale, Math.Max(2, s.Width * scale), Math.Max(2, s.Height * scale));

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0 ? 640 : availableSize.Width;
        double scale = Scale(w);
        double h = Math.Max(40, spanH * scale + Pad * 2);
        return new(w, double.IsInfinity(availableSize.Height) ? h : Math.Min(h, availableSize.Height));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth > 0 ? ActualWidth : DesiredSize.Width;
        double h = ActualHeight > 0 ? ActualHeight : DesiredSize.Height;
        double scale = Math.Min(Scale(w), Math.Max(0.05, (Math.Max(1, h) - Pad * 2) / spanH));
        var plainFill = TryFindResource("CardBackground") as Brush ?? TryFindResource("Palette.1E2430") as Brush ?? CachedBrush(Color.FromRgb(0x23, 0x29, 0x36));
        var plainBorder = TryFindResource("CardBorder") as Brush ?? CachedBrush(Color.FromRgb(0x40, 0x4A, 0x5E));
        var accent = TryFindResource("Accent") as Brush ?? CachedBrush(Color.FromRgb(0x4C, 0x9F, 0xFF));
        var borderPen = new Pen(plainBorder, 1);
        var selectPen = new Pen(accent, 2);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double fontSize = Math.Clamp(scale * 9.5, 7, 12);

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        if (outline)
        {
            double round = Math.Min(14, Math.Min(spanW, spanH) * scale * 0.25);
            dc.PushOpacity(0.6);
            dc.DrawRoundedRectangle(null, new Pen(TryFindResource("Muted") as Brush ?? plainBorder, 1), new Rect(Pad / 2, Pad / 2, spanW * scale + Pad, spanH * scale + Pad), round, round);
            dc.Pop();
        }
        for (int i = 0; i < spots.Count; i++)
        {
            var s = spots[i];
            var rect = SpotRect(s, scale);
            bool hasLive = colours.TryGetValue(s.Id, out var c) && (c.R != 0 || c.G != 0 || c.B != 0);
            Brush fill = hasLive ? CachedBrush(c) : plainFill;
            double radius = Math.Min(4, Math.Min(rect.Width, rect.Height) * 0.25);

            if (s.Angle != 0) dc.PushTransform(new RotateTransform(s.Angle, rect.X + rect.Width / 2, rect.Y + rect.Height / 2));

            dc.DrawRoundedRectangle(fill, borderPen, rect, radius, radius);
            if (selected.Contains(s.Id))
            {
                dc.DrawRoundedRectangle(null, HaloDark, rect, radius, radius);
                dc.DrawRoundedRectangle(null, selectPen, rect, radius, radius);
            }
            if (IsKeyboardFocused && i == focused)
            {
                var fRect = new Rect(rect.X + 1.5, rect.Y + 1.5, Math.Max(1, rect.Width - 3), Math.Max(1, rect.Height - 3));
                dc.DrawRoundedRectangle(null, FocusPen, fRect, radius, radius);
            }

            if (!string.IsNullOrEmpty(s.Label) && rect.Width >= 10 && rect.Height >= 10)
            {
                Brush textBrush = hasLive ? (Luminance(c) > 0.55 ? DarkText : LightText) : (TryFindResource("Palette.E8EEF6") as Brush ?? LightText);
                var ft = new FormattedText(s.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, fontSize, textBrush, dpi)
                {
                    MaxTextWidth = Math.Max(1, rect.Width - 3),
                    MaxLineCount = 1,
                    TextAlignment = TextAlignment.Center,
                    Trimming = TextTrimming.CharacterEllipsis,
                };
                dc.DrawText(ft, new Point(rect.X + 1.5, rect.Y + (rect.Height - ft.Height) / 2));
            }

            if (s.Angle != 0) dc.Pop();
        }

        if (dragging)
        {
            var r = new Rect(dragStart, dragNow);
            dc.PushOpacity(0.25); dc.DrawRectangle(accent, null, r); dc.Pop();
            dc.DrawRectangle(null, new Pen(accent, 1), r);
        }
    }

    int HitTestIndex(Point p)
    {
        double w = ActualWidth > 0 ? ActualWidth : DesiredSize.Width;
        double h = ActualHeight > 0 ? ActualHeight : DesiredSize.Height;
        double scale = Math.Min(Scale(w), Math.Max(0.05, (Math.Max(1, h) - Pad * 2) / spanH));
        for (int i = spots.Count - 1; i >= 0; i--)
            if (SpotRect(spots[i], scale).Contains(p)) return i;
        return -1;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var p = e.GetPosition(this);
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        dragStart = dragNow = p;
        dragAdditive = ctrl;
        dragBase = [.. selected];
        dragging = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!IsMouseCaptured) return;
        var p = e.GetPosition(this);
        if (!dragging && (p - dragStart).Length > 4) dragging = true;
        if (dragging)
        {
            dragNow = p;
            ApplyDrag(new Rect(dragStart, dragNow), dragAdditive, dragBase);
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        if (dragging)
        {
            dragging = false;
            InvalidateVisual();
        }
        else
        {
            ClickAt(e.GetPosition(this), dragAdditive);
        }
        e.Handled = true;
    }

    internal void ClickAt(Point p, bool ctrl)
    {
        int idx = HitTestIndex(p);
        if (idx < 0)
        {
            if (!ctrl) SelectNone();
            return;
        }
        focused = idx;
        int id = spots[idx].Id;
        if (ctrl)
        {
            if (!selected.Remove(id)) selected.Add(id);
        }
        else
        {
            selected.Clear();
            selected.Add(id);
        }
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    internal void DragRect(Rect rect, bool ctrl)
    {
        ApplyDrag(rect, ctrl, [.. selected]);
    }

    void ApplyDrag(Rect rect, bool ctrl, HashSet<int> baseSelection)
    {
        double w = ActualWidth > 0 ? ActualWidth : DesiredSize.Width;
        double h = ActualHeight > 0 ? ActualHeight : DesiredSize.Height;
        double scale = Math.Min(Scale(w), Math.Max(0.05, (Math.Max(1, h) - Pad * 2) / spanH));
        selected.Clear();
        if (ctrl) foreach (int id in baseSelection) selected.Add(id);
        foreach (var s in spots)
            if (SpotRect(s, scale).IntersectsWith(rect)) selected.Add(s.Id);
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (HandleKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
    }

    internal bool HandleKey(Key key, ModifierKeys mods)
    {
        if (spots.Count == 0) return false;
        if (key == Key.A && mods.HasFlag(ModifierKeys.Control)) { SelectAll(); return true; }
        if (key == Key.Escape) { SelectNone(); return true; }
        if (key == Key.Space)
        {
            if (focused < 0 || focused >= spots.Count) focused = 0;
            int id = spots[focused].Id;
            if (!selected.Remove(id)) selected.Add(id);
            InvalidateVisual();
            SelectionChanged?.Invoke();
            return true;
        }
        int dx = key == Key.Right ? 1 : key == Key.Left ? -1 : 0;
        int dy = key == Key.Down ? 1 : key == Key.Up ? -1 : 0;
        if (dx == 0 && dy == 0) return false;
        if (focused < 0 || focused >= spots.Count) { focused = 0; InvalidateVisual(); return true; }
        int next = FindNeighbour(focused, dx, dy);
        if (next >= 0) { focused = next; InvalidateVisual(); }
        return true;
    }

    int FindNeighbour(int from, int dx, int dy)
    {
        var s = spots[from];
        double cx = s.X + s.Width / 2, cy = s.Y + s.Height / 2;
        int best = -1;
        double bestScore = double.MaxValue;
        for (int i = 0; i < spots.Count; i++)
        {
            if (i == from) continue;
            var t = spots[i];
            double tx = t.X + t.Width / 2 - cx, ty = t.Y + t.Height / 2 - cy;
            double primary = dx != 0 ? tx * dx : ty * dy;
            double secondary = dx != 0 ? Math.Abs(ty) : Math.Abs(tx);
            if (primary <= 1) continue;
            double score = primary + secondary * 3;
            if (score < bestScore) { bestScore = score; best = i; }
        }
        return best;
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if (focused < 0 && spots.Count > 0) focused = 0;
        InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        InvalidateVisual();
    }

    SolidColorBrush CachedBrush(Color c)
    {
        uint key = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        if (!brushCache.TryGetValue(key, out var b))
        {
            if (brushCache.Count > 512) brushCache.Clear();
            b = Freeze(new SolidColorBrush(c));
            brushCache[key] = b;
        }
        return b;
    }

    static double Luminance(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
    static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    protected override AutomationPeer OnCreateAutomationPeer() => new LightMapPeer(this);

    sealed class LightMapPeer(LightMap owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetNameCore() =>
            $"{AutomationProperties.GetName(owner)}: {owner.spots.Count} lights, {owner.selected.Count} selected";
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
    }
}
