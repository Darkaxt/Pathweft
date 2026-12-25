using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileExplorer.StartMenu;

/// SAB-07 (S6d): the menu's look as StartAllBack draws it for its settings. Every style shares one window glass: the
/// desktop behind the menu blurred (acrylic, or a plain blur with "blur" off) under a tint at the menu's translucency,
/// light #F3F3F3 or the dark tint, as measured beside StartAllBack. Default draws its rows, bands and box in code
/// (StartAllBack's Default has no theme file); Windows 7 and Plain8 (Pathweft's own, SAB-27) or another style file in
/// StartAllBack's Styles folder draw them from their StartPanelPriv and SearchBox parts (StartMenuTheme), the
/// Composited class over glass in light mode and the Dark class in dark mode when the style has one.
internal sealed class StartMenuSkin
{
    internal StartMenuTheme Theme { get; }
    /// The settings this look was made for.
    internal StartMenuOptions Options { get; }
    internal bool Dark { get; }
    internal int Alpha { get; }
    internal int Blur { get; }
    readonly string[] classes;

    StartMenuSkin(StartMenuOptions options, StartMenuTheme theme)
    {
        Options = options; Theme = theme; Dark = options.Dark; Alpha = options.Alpha; Blur = options.Blur;
        classes = theme == null ? [] : Dark && theme.Has("StartPanelDark::StartPanelPriv") ? ["StartPanelDark::StartPanelPriv"] : ["StartPanelComposited::StartPanelPriv"];
    }

    internal static StartMenuSkin For(StartMenuOptions o) => new(o, StartMenuTheme.ForStyle(o.AlterStyle));

    internal bool Themed => Theme != null;
    internal StartMenuTheme.Part Part(int id) => Theme?.Get(id, classes);
    internal StartMenuTheme.Part SearchPart(int id) => Theme?.Search(id);

    // ---- the parts StartAllBack's StartPanelPriv numbers ----
    internal const int SearchBox = 1, AllProgramsBand = 2, AllProgramsArrow = 5, ProgramsBack = 6, ProgramsSeparator = 8, PlacesBack = 9,
        PlacesBottom = 14, AllProgramsButton = 16, ProgramsBottom = 18, SplitButton = 23, PlaceArrow = 25, LeftItemHot = 28, SignOut = 37, PlaceHot = 36,
        // while searching a theme's panel is other parts: one back across both columns, its own All Programs band and bottom
        SearchBack = 20, SearchBand = 22, SearchBottom = 19, SearchBottomRight = 15, ResultHot = 29;
    internal const int SearchGlyph = 3;

    // ---- the layout, in the menu's units (Default measured at 100 %, the themes from their parts' geometry) ----
    internal double Width => 441;
    /// SAB-12: how much wider StartAllBack makes the menu while a jump list fills the right column.
    internal double JumpWiden => 49;
    internal double MinHeight => Themed ? 523 : 528;
    internal double LeftWidth => Themed ? 261 : 262;
    /// Default: the left column's separator on the All Programs row's top edge and the full-width one on the bottom
    /// band's, each row taking its line.
    internal double AllProgramsHeight => Themed ? 30 : 28;
    internal double BottomHeight => Themed ? 54 : 48;
    /// The bottom band's visible height: a theme's 54-pixel bottom parts show whole above the taskbar, as StartAllBack's
    /// do beside Pathweft's in the guest (S112; S6d's "8 under the taskbar" put the band and the menu 8 pixels low).
    internal double BottomVisible => Themed ? 54 : 48;
    /// The search box in the bottom band (left, top, width, height), the Sign out button and its arrow beside it in the
    /// right column's part of the band (left, top, height).
    /// A style with a SearchBox part (Windows 7) has StartAllBack's 223 x 24 box one pixel up and left of Plain8's
    /// (guest, S112, #22).
    internal Rect SearchRect => PictureFramed ? new Rect(20, 11, 223, 24) : Themed ? new Rect(21, 12, 222, 22) : new Rect(13, 12, 235, 24);
    internal Rect SignOutRect => Themed ? new Rect(6, 11, 80, 24) : new Rect(3, 12, 82, 24);
    /// Where the right column's first row starts, below the user picture.
    internal double PlacesTop => Themed ? 41 : 50;
    /// The space under the right column's last row: a theme's is 8 (StartAllBack's beside Pathweft's in the guest, S112).
    internal double PlacesBelow => Themed ? 8 : 4;
    /// The menu's distance from the screen's edge beside the orb: StartAllBack's Default floats 8 pixels in.
    internal double EdgeGap => Themed ? 0 : 8;
    /// The user picture: its size, how far it rises above the menu, its centre across the menu, and its frame.
    /// Windows 7 puts the picture in its glass frame; Plain8 shows Default's circle (guest, S112). Of the two styles only
    /// Windows 7 has a SearchBox class, which is what tells them apart here.
    internal bool PictureFramed => Themed && SearchPart(SearchBox) != null;
    internal double PictureSize => PictureFramed ? 48 : 64;
    internal double PictureFrame => PictureFramed ? 56 : 64;
    internal double PictureRise => PictureFramed ? 24 : 28;
    /// Measured beside StartAllBack's in the guest (S112): 350 from the menu's left edge in every style.
    internal double PictureCentre => 350;

    // ---- colours ----
    /// The glass's tint at full strength, as StartAllBack makes it (its glass routine, read in S112): Windows' Start
    /// shade of the accent when it is shown on Start, else #F3F3F3 light and #202020 dark; under a visual style that
    /// colour moves 25/255 of the way to #B0B0B0 (light, 236) or to white (dark, 53).
    internal Color Tint
    {
        get
        {
            var c = Dark && Options.StartAccent is int a ? Color.FromRgb((byte)a, (byte)(a >> 8), (byte)(a >> 16))
                : Dark ? DarkTint : Color.FromRgb(0xF3, 0xF3, 0xF3);
            if (!Themed) return c;
            byte to = Dark ? (byte)0xFF : (byte)0xB0;
            static byte Mix(byte from, byte to) => (byte)((from * 230 + to * 25) / 255);
            return Color.FromRgb(Mix(c.R, to), Mix(c.G, to), Mix(c.B, to));
        }
    }
    internal static readonly Color DarkTint = Color.FromRgb(0x20, 0x20, 0x20);

    Brush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    Brush PartText(int part, Color fallback) => Solid(Part(part)?.Text ?? fallback);
    Color Ink => Dark ? Colors.White : Colors.Black;
    internal Brush LeftText => Themed ? PartText(ProgramsBack, Ink) : Solid(Ink);
    internal Brush RightText => Themed ? PartText(PlacesBack, Ink) : Solid(Ink);
    internal bool RightTextLight => RightText is SolidColorBrush { Color: var c } && c.R + c.G + c.B > 384;
    internal Brush AllProgramsText => Themed ? PartText(AllProgramsBand, Ink) : Solid(Ink);
    internal Brush SignOutText => Themed ? PartText(SignOut, Ink) : Solid(Ink);
    /// A checked search-match toggle: the menu's own translucent box in Windows' accent colour.
    internal Brush NewFill { get { var a = SystemParameters.WindowGlassColor; return Solid(Color.FromArgb(Dark ? (byte)0x66 : (byte)0x48, a.R, a.G, a.B)); } }

    /// New programs in All Programs (SAB-08, owner 2026-12-04): a program gets a small dot in Windows' accent colour at
    /// its name's bottom right; a folder, and All Programs, the count of new programs it holds. No row fill.
    internal FrameworkElement NewMark(int count, bool dot)
    {
        var a = SystemParameters.WindowGlassColor;
        var accent = Solid(Color.FromRgb(a.R, a.G, a.B));
        if (dot) return new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = accent, Margin = new Thickness(5, 0, 0, 3), VerticalAlignment = VerticalAlignment.Bottom };
        bool light = a.R * 299 + a.G * 587 + a.B * 114 > 150000;
        return new Border
        {
            Background = accent, CornerRadius = new CornerRadius(6.5), Height = 13, MinWidth = 13, Padding = new Thickness(3.5, 0, 3.5, 0),
            Margin = new Thickness(6, 0, 0, 1), VerticalAlignment = VerticalAlignment.Bottom,
            Child = new TextBlock { Text = count.ToString(), FontSize = 9.5, Foreground = light ? Brushes.Black : Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
    }

    /// An entry's new mark: the dot for a new program, the count for a folder holding new programs, else none. Only a
    /// folder All Programs marked new is opened to count, so other menus (This PC, Recent Items) are never read for it.
    internal FrameworkElement NewMark(Entry e)
    {
        if (!e.New) return null;
        if (e.Children == null) return NewMark(0, true);
        int n = StartMenuItems.Flatten(e.Children()).Count(x => x.New);
        return n > 0 ? NewMark(n, false) : null;
    }

    /// The name with its mark at its bottom right, or the name alone.
    internal static UIElement Marked(TextBlock text, FrameworkElement mark)
    {
        if (mark == null) return text;
        var p = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(mark, Dock.Right); p.Children.Add(mark); p.Children.Add(text);
        return p;
    }
    internal Brush Muted => Solid(Dark ? Color.FromRgb(0xA0, 0xA0, 0xA0) : Color.FromRgb(0x60, 0x60, 0x60));
    /// Default's separators: grey at about a fifth (light) or a quarter (dark).
    /// Default's right-column line, measured on StartAllBack's: 6 pixels in from each side, 2 below the row above.
    internal static readonly Thickness DefaultPlacesLine = new(6, 2, 6, 0);
    internal Brush Separator => Solid(Color.FromArgb(Dark ? (byte)0x3B : (byte)0x33, 0x6E, 0x6E, 0x6E));
    /// Default's bottom band, a shade darker than the panel. Measured against StartAllBack's over black, grey and white
    /// wallpapers (#24, S115): light, the band is the panel darkened by black at 0x06; dark, the band is the bare glass
    /// and the panel above it is lighter instead (BodyLift).
    internal Brush BottomBand => Dark ? Brushes.Transparent : Solid(Color.FromArgb(0x06, 0, 0, 0));
    /// Default dark's panel above the bottom band: the glass lifted by white at 0x07 (StartAllBack's measured 6 levels
    /// over black, 3 over white); none in light.
    internal Brush BodyLift => Dark ? Solid(Color.FromArgb(0x07, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent;
    /// The search box is dark only when apps are dark too: with the shell dark and apps light StartAllBack keeps it white.
    bool SearchDark => Dark && Options.AppsDark;
    internal Brush SearchFill => Solid(SearchDark ? Color.FromRgb(0x19, 0x19, 0x19) : Colors.White);
    internal Brush SearchEdge => Solid(SearchDark ? Color.FromRgb(0x51, 0x51, 0x51) : Color.FromRgb(0xAA, 0xAA, 0xAA));
    internal Brush SearchText => Solid(SearchDark ? Colors.White : Colors.Black);
    internal Brush SearchHint => Solid(SearchDark ? Color.FromRgb(0x9A, 0x9A, 0x9A) : Color.FromRgb(0x6D, 0x6D, 0x6D));
    /// Default's highlighted row: white over the glass, its 1-pixel edge fainter than its inside, rounded (measured:
    /// light #F3F3F3 panel edge at 24 %, inside at 39 %; dark #252525 to #373737 and #3F3F3F).
    Brush HotFill => Solid(Dark ? Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x31, 0xFF, 0xFF, 0xFF));
    Brush HotEdge => Solid(Dark ? Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF));
    Brush PressedFill => Solid(Dark ? Color.FromArgb(0x04, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));

    /// A button's look in its state (1 normal, 2 hot or selected, 3 pressed, 4 disabled): its theme part's frame for
    /// that state, or Default's box.
    internal void DrawState(DrawingContext dc, SkinButton.Area area, int state, Rect r)
    {
        // a new program in the programs list (state 5, S114): the theme's row part in its fourth image, Windows 7's
        // orange, or under Default StartAllBack's faint warm fill (measured: 250,250,246 on the light panel's 249,
        // 31,31,30 on the dark panel's 22). Frame takes the state number, so the fourth image is state 4.
        if (state == 5)
        {
            if (Themed && Part(LeftItemHot) is { Image: not null } row) ThemePart.NineGrid(dc, ThemePart.Frame(row, row.Image, 4), row.Sizing, r, row.Stretch);
            else if (!Themed) dc.DrawRoundedRectangle(Solid(Color.FromArgb(Dark ? (byte)0x0A : (byte)0x20, 0xFF, 0xFF, 0xE0)), null, r, 4, 4);
            return;
        }
        if (Themed)
        {
            int id = area switch
            {
                SkinButton.Area.AllPrograms => AllProgramsButton,
                SkinButton.Area.SignOut => SignOut,
                SkinButton.Area.SplitArrow => SplitButton,
                SkinButton.Area.RightItem => PlaceHot,
                SkinButton.Area.Result => ResultHot,
                _ => LeftItemHot,
            };
            var part = Part(id);
            // the rows' highlight parts have no normal frame: they draw only when hot or pressed
            bool rowPart = area is SkinButton.Area.RightItem or SkinButton.Area.LeftItem or SkinButton.Area.Result;
            if (part?.Image != null && (!rowPart || state >= 2))
                ThemePart.NineGrid(dc, ThemePart.Frame(part, part.Image, rowPart ? state - 1 : state), part.Sizing, r, part.Stretch);
            if (part?.Image == null && state >= 2) DefaultBox(dc, state, r);
            return;
        }
        if (state >= 2 && state != 4) DefaultBox(dc, state, r);
    }

    void DefaultBox(DrawingContext dc, int state, Rect r)
    {
        dc.DrawRoundedRectangle(HotEdge, null, r, 4, 4);
        if (r.Width > 2 && r.Height > 2) dc.DrawRoundedRectangle(state == 3 ? PressedFill : HotFill, null, new Rect(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2), 3, 3);
    }

    // ---- the window glass ----

    /// The glass under the whole window (which is therefore exactly the panel), set as StartAllBack sets it: acrylic
    /// when blur is on and the menu isn't opaque, else plain transparency, with the tint at the menu's translucency and
    /// StartAllBack's accent flags (0x11 for blur 1, 0x13 otherwise, and the four edges); DWM's rounded corners for
    /// Default, square for a theme, whose parts draw their own edges.
    /// SAB-34: DWM loses a window's blur when the graphics driver is replaced or restarted, and tells nobody. A hidden window about to
    /// be shown has its glass taken off and put on anew.
    internal void ApplyGlass(IntPtr handle, bool anew = false)
    {
        var t = Tint;
        bool acrylic = Blur != 0 && Alpha != 255;
        if (anew) Set(default);
        Set(new AccentPolicy { AccentState = acrylic ? 4 : 2, AccentFlags = (acrylic && Blur == 1 ? 0x11 : 0x13) | 0x1E0, GradientColor = (uint)(Alpha << 24 | t.B << 16 | t.G << 8 | t.R) });
        void Set(AccentPolicy accent)
        {
            int size = Marshal.SizeOf<AccentPolicy>();
            var p = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, p, false);
                var data = new CompositionAttributeData { Attribute = 19, Data = p, Size = size };
                SetWindowCompositionAttribute(handle, ref data);
            }
            finally { Marshal.FreeHGlobal(p); }
        }
        int corners = Themed ? 1 : 2; // DWMWCP_DONOTROUND, DWMWCP_ROUND
        DwmSetWindowAttribute(handle, 33, ref corners, sizeof(int));
        int dark = Dark ? 1 : 0;
        DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
    }

    [StructLayout(LayoutKind.Sequential)] struct AccentPolicy { public int AccentState, AccentFlags; public uint GradientColor; public int AnimationId; }
    [StructLayout(LayoutKind.Sequential)] struct CompositionAttributeData { public int Attribute; public IntPtr Data; public int Size; }
    [DllImport("user32.dll")] static extern int SetWindowCompositionAttribute(IntPtr h, ref CompositionAttributeData data);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attribute, ref int value, int size);
}

/// A menu button drawn as StartAllBack draws it: no template of its own but its content, under it the theme part's
/// frame for its state (or Default's box), and Background for a new program's highlight.
internal sealed class SkinButton : Button
{
    internal enum Area { LeftItem, RightItem, AllPrograms, SignOut, SplitArrow, Result }

    static readonly ControlTemplate template = MakeTemplate();
    static ControlTemplate MakeTemplate()
    {
        var t = new ControlTemplate(typeof(SkinButton));
        var p = new FrameworkElementFactory(typeof(ContentPresenter));
        p.SetValue(MarginProperty, new TemplateBindingExtension(PaddingProperty));
        p.SetValue(HorizontalAlignmentProperty, new TemplateBindingExtension(HorizontalContentAlignmentProperty));
        p.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        t.VisualTree = p;
        t.Seal();
        return t;
    }

    internal Area Kind { get; }
    StartMenuSkin skin;
    bool selected;
    internal StartMenuSkin Skin { get => skin; set { skin = value; InvalidateVisual(); } }
    /// Shown as hot without the pointer: the search result Enter opens.
    internal bool Selected { get => selected; set { if (selected != value) { selected = value; InvalidateVisual(); } } }
    /// A new program in the programs list: drawn new, as StartAllBack draws it, while it isn't hot or pressed.
    internal bool IsNew { get; set; }

    internal SkinButton(Area kind, StartMenuSkin skin)
    {
        Kind = kind; this.skin = skin;
        Template = template; FocusVisualStyle = null; Background = Brushes.Transparent; BorderThickness = new Thickness(0);
        Padding = new Thickness(8, 0, 8, 0);
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
    }

    int State => !IsEnabled ? 4 : IsPressed ? 3 : IsMouseOver || IsKeyboardFocused || selected ? 2 : IsNew ? 5 : 1;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsMouseOverProperty || e.Property == IsPressedProperty || e.Property == IsKeyboardFocusedProperty
            || e.Property == BackgroundProperty || e.Property == IsEnabledProperty) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var r = new Rect(RenderSize);
        if (r.Width <= 0 || r.Height <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, r); // the whole row takes the pointer
        if (Background is Brush b && !ReferenceEquals(b, Brushes.Transparent)) dc.DrawRoundedRectangle(b, null, r, 4, 4);
        skin?.DrawState(dc, Kind, State, r);
    }
}

/// The search box's frame: the theme's SearchBox part for its state (normal, hot, disabled, focused), or Default's
/// white (dark: near-black) box with its grey edge.
internal sealed class SearchFrame : FrameworkElement
{
    StartMenuSkin skin;
    bool hot, focused;
    internal StartMenuSkin Skin { get => skin; set { skin = value; InvalidateVisual(); } }
    internal void Show(bool hot, bool focused) { if (this.hot != hot || this.focused != focused) { this.hot = hot; this.focused = focused; InvalidateVisual(); } }

    internal SearchFrame() { IsHitTestVisible = false; SnapsToDevicePixels = true; }

    protected override void OnRender(DrawingContext dc)
    {
        var r = new Rect(RenderSize);
        if (skin == null || r.Width <= 0) return;
        if (skin.SearchPart(StartMenuSkin.SearchBox) is { Image: not null } part)
        {
            // on whole device pixels: the box can land half a pixel down in the band, which blurred its edge over two
            // rows where StartAllBack's is one (guest, S112)
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var at = PresentationSource.FromVisual(this) is { RootVisual: { } top } ? TransformToAncestor(top).Transform(new Point()) : new Point();
            dc.PushTransform(new TranslateTransform(Math.Round(at.X * scale) / scale - at.X, Math.Round(at.Y * scale) / scale - at.Y));
            // StartAllBack composites the part twice: its edge rows (63, 173 over the white inside) are the frame's
            // premultiplied pixels drawn over themselves (guest, S112, #22)
            var frame = ThemePart.Frame(part, part.Image, focused ? 4 : hot ? 2 : 1);
            ThemePart.NineGrid(dc, frame, part.Sizing, r, part.Stretch);
            ThemePart.NineGrid(dc, frame, part.Sizing, r, part.Stretch);
            dc.Pop();
            return;
        }
        var box = new Rect(0.5, 0.5, r.Width - 1, r.Height - 1);
        if (skin.Themed)
        {
            // a style without a SearchBox part (Plain8): StartAllBack's square one-pixel box, measured in the guest with
            // the box focused: a blue edge on white (light), a white edge on near-black (dark)
            var edge = focused ? new SolidColorBrush(skin.Dark ? Colors.White : Color.FromRgb(38, 131, 216)) : skin.SearchEdge;
            var square = new Pen(edge, 1); square.Freeze();
            dc.DrawRectangle(skin.SearchFill, square, box);
            return;
        }
        var pen = new Pen(skin.SearchEdge, 1); pen.Freeze();
        dc.DrawRoundedRectangle(skin.SearchFill, pen, box, 3, 3);
    }
}

/// StartAllBack's user picture above the menu: its own small window, so the menu's glass stays the panel's shape. It
/// never takes the foreground (the menu stays active); a click opens Your info. Default shows the picture in a circle
/// with a light ring and, while a right-column item is hot, that item's large icon instead; a theme shows it in a
/// glass frame, the item's icon inside the frame.
internal sealed class StartMenuPicture : Window
{
    readonly Grid root = new();
    readonly Image image = new() { Stretch = Stretch.UniformToFill };
    readonly Image icon = new() { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
    readonly Border clip = new();
    // StartAllBack's picture for an account without one: Segoe Fluent Icons' contact glyph on a grey square
    readonly TextBlock glyph = new() { Text = "\uEA8C", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Border noPicture = new();
    readonly Border ring = new() { IsHitTestVisible = false };
    StartMenuSkin skin;
    internal event Action Clicked;

    internal StartMenuPicture()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; Topmost = true; ShowActivated = false; Focusable = false;
        noPicture.Child = glyph;
        clip.Child = new Grid { Children = { noPicture, image } };
        root.Children.Add(clip); root.Children.Add(icon); root.Children.Add(ring);
        Content = root;
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, _) => Clicked?.Invoke();
        System.Windows.Automation.AutomationProperties.SetName(this, "User picture");
        SourceInitialized += (_, _) =>
        {
            var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000000 | 0x80); // no activation, tool window
        };
    }

    internal BitmapSource Picture { set { image.Source = value; noPicture.Visibility = value == null ? Visibility.Visible : Visibility.Collapsed; } }

    internal void Restyle(StartMenuSkin s)
    {
        skin = s;
        Width = Height = s.PictureFrame;
        double inner = s.PictureSize, pad = (s.PictureFrame - inner) / 2;
        clip.Width = clip.Height = inner; icon.Width = icon.Height = Math.Min(48, inner);
        // measured in StartAllBack's code: the glyph at 36/64 of the picture, grey #8F8F8F on #E6E6E6, or white on #666666
        glyph.FontSize = inner * 36 / 64;
        glyph.Foreground = new SolidColorBrush(s.Dark ? Colors.White : Color.FromRgb(0x8F, 0x8F, 0x8F));
        noPicture.Background = new SolidColorBrush(s.Dark ? Color.FromRgb(0x66, 0x66, 0x66) : Color.FromRgb(0xE6, 0xE6, 0xE6));
        if (s.PictureFramed)
        {
            // a glass frame: a translucent white rim with a light outer edge, the picture square inside it
            clip.CornerRadius = new CornerRadius(2);
            clip.Clip = null;
            ring.CornerRadius = new CornerRadius(5);
            ring.BorderThickness = new Thickness(pad);
            ring.BorderBrush = new LinearGradientBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x90, 0xD8, 0xE4, 0xEE), 90);
            ring.Background = Brushes.Transparent;
        }
        else
        {
            clip.Clip = new EllipseGeometry(new Point(inner / 2, inner / 2), inner / 2, inner / 2);
            ring.CornerRadius = new CornerRadius(inner / 2);
            ring.BorderThickness = new Thickness(1);
            ring.BorderBrush = new SolidColorBrush(Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF));
        }
        ShowIcon(null);
    }

    /// The hot right-column item's large icon in the picture's place, or the picture again (null).
    internal void ShowIcon(ImageSource item)
    {
        icon.Source = item;
        bool showing = item != null;
        icon.Visibility = showing ? Visibility.Visible : Visibility.Collapsed;
        clip.Visibility = showing ? Visibility.Hidden : Visibility.Visible;
        // StartAllBack shows the item's icon alone, without the circle or a theme's frame
        ring.Visibility = showing ? Visibility.Hidden : Visibility.Visible;
#if DEBUG
        // S6d guest check: what WPF itself draws in the picture window while an item's icon shows
        if (showing && Environment.GetEnvironmentVariable("PATHWEFT_PICTURE_DUMP") is { Length: > 0 } dump)
            Dispatcher.BeginInvoke(() =>
            {
                var bmp = new RenderTargetBitmap(Math.Max(1, (int)ActualWidth), Math.Max(1, (int)ActualHeight), 96, 96, PixelFormats.Pbgra32);
                bmp.Render(root);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp));
                using var f = System.IO.File.Create(System.IO.Path.Combine(dump, "picture-" + DateTime.Now.ToString("HHmmss") + ".png"));
                png.Save(f);
            }, System.Windows.Threading.DispatcherPriority.Render);
#endif
    }

    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
}
