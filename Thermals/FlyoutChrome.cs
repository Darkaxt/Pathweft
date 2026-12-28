using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using FileExplorer.StartMenu;
using Microsoft.Win32;
using Rectangle = System.Drawing.Rectangle;

namespace FileExplorer.Thermals;

/// QUICK-02 (owner, 2026-12-22: "The design should be consistent with the taskbar"): the panels opened from the taskbar (Quick
/// controls and Thermals) wear the Start menu's own glass, tint and text (StartMenuSkin, SAB-07: Pathweft's Start menu
/// settings, which began as StartAllBack's), read again at each opening, and stand above the taskbar however tall they grow.
internal sealed class FlyoutChrome
{
    internal const double Gap = 8;
    readonly Window window;
    Rectangle anchor;
    bool placed;

    internal StartMenuSkin Skin { get; private set; }
#if DEBUG
    /// Verification: the work area to use; positions are recorded here instead of moving the window onto the desktop.
    internal Rectangle? WorkForVerification;
    internal Point PlacedForVerification;
#endif

    internal FlyoutChrome(Window window)
    {
        this.window = window;
        window.WindowStyle = WindowStyle.None;
        window.ResizeMode = ResizeMode.NoResize;
        window.ShowInTaskbar = false;
        window.Topmost = true;
        window.ShowActivated = true;
        Dress();
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            HwndSource.FromHwnd(handle).CompositionTarget.BackgroundColor = Colors.Transparent;
            var all = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(handle, ref all);
            Skin.ApplyGlass(handle);
        };
        // The content arrives after the panel opens (tiles, a warning): it grows upwards, never down over the taskbar.
        window.SizeChanged += (_, _) => { if (placed && window.IsVisible) Place(); };
        window.DpiChanged += (_, _) => window.Dispatcher.BeginInvoke(() => { if (placed && window.IsVisible) Place(); }); // moved onto a screen of another scale
    }

    /// The skin and its colours as resources of the window, so every control in it follows.
    void Dress()
    {
        Skin = StartMenuSkin.For(StartMenuOptions.Read());
        // The panels are the bare glass: a style's own text colours belong on the images it draws over the Start menu's.
        // AMB-54: with high contrast, or Windows' transparency off, nothing shines through
        bool contrast = SystemParameters.HighContrast, plain = contrast || !Transparency();
        var text = contrast ? SystemColors.WindowTextColor : Skin.Dark ? Colors.White : Colors.Black;
        var ground = contrast ? SystemColors.WindowColor : Skin.Tint;
        window.Background = plain ? Solid(Color.FromRgb(ground.R, ground.G, ground.B)) : Brushes.Transparent;
        SolidColorBrush Over(byte alpha) => Solid(Color.FromArgb(alpha, text.R, text.G, text.B));
        var r = window.Resources;
        StartMenuWindow.ThemeResources(r, Skin, text);
        foreach (var (key, alpha) in new (string, byte)[]
        {
            ("Palette.D0FFFFFF", 0xD0), ("Palette.14FFFFFF", 0x14), ("Palette.10FFFFFF", 0x10), ("Palette.0DFFFFFF", 0x0D), ("Palette.1AFFFFFF", 0x40),
            ("Palette.A8B4C4", 0xC4), ("Muted", 0xC4), ("CardBorder", 0x24), ("Palette.252B36", 0x12),
            ("Flyout.Tile", 0x12), ("Flyout.Edge", 0x16), ("Flyout.Line", 0x1C),
        }) r[key] = Over(alpha);
        var on = contrast ? SystemColors.HighlightColor : AccentShade(Skin.Dark);
        r["Accent"] = r["Flyout.On"] = Solid(on);
        r["Flyout.OnText"] = Solid(contrast ? SystemColors.HighlightTextColor : on.R * 299 + on.G * 587 + on.B * 114 > 140_000 ? Colors.Black : Colors.White);
        r["Flyout.Band"] = Solid(Color.FromArgb(Skin.Dark ? (byte)0x1E : (byte)0x0C, 0, 0, 0));
        // Readings and graphs lie on a darker (lighter in light mode) inset, where the status colours keep their hue; one that would
        // still be hard to read moves towards the text colour until it isn't.
        var inset = Skin.Dark ? Color.FromArgb(0x80, 0, 0, 0) : Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF);
        r["Flyout.Inset"] = Solid(inset);
        Surface = Mix(ground, Color.FromRgb(inset.R, inset.G, inset.B), inset.A / 255.0);
        foreach (string key in StatusColours)
            if (Application.Current.TryFindResource(key) is SolidColorBrush { Color: var c }) r[key] = Solid(Legible(c, Surface, text));
        window.Foreground = Solid(text);
    }

    internal static readonly string[] StatusColours = ["RiskHigh", "TransferWarn", "NetworkAllowed"];
    /// What the inset looks like over the glass at its full tint.
    internal Color Surface { get; private set; }

    static Color Mix(Color a, Color b, double f) => Color.FromRgb((byte)(a.R + (b.R - a.R) * f), (byte)(a.G + (b.G - a.G) * f), (byte)(a.B + (b.B - a.B) * f));

    /// WCAG's contrast ratio of two colours; 4.5 is its minimum for text.
    internal static double Contrast(Color a, Color b)
    {
        static double Light(Color c)
        {
            static double Part(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        }
        double x = Light(a), y = Light(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    static Color Legible(Color c, Color over, Color text)
    {
        for (double f = 0; f < 1; f += 0.05) if (Contrast(Mix(c, text, f), over) >= 4.5) return Mix(c, text, f);
        return text;
    }

#if DEBUG
    internal static bool? TransparencyForVerification;
#endif
    static bool Transparency()
    {
#if DEBUG
        if (TransparencyForVerification is { } told) return told;
#endif
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("EnableTransparency") is not 0;
    }

    static SolidColorBrush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// The shade Windows fills an active quick setting with: the accent's second lighter shade in dark mode, its first darker
    /// one in light mode (Explorer\Accent's AccentPalette: eight RGBA colours, lightest first, the accent fourth).
    internal static Color AccentShade(bool dark)
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartMenuOptions.AccentKey);
        if (key?.GetValue("AccentPalette") is byte[] { Length: >= 32 } p) { int i = dark ? 4 : 16; return Color.FromRgb(p[i], p[i + 1], p[i + 2]); }
        var a = SystemParameters.WindowGlassColor;
        byte Mix(byte v) => (byte)(dark ? v + (255 - v) * 0.6 : v * 0.8);
        return Color.FromRgb(Mix(a.R), Mix(a.G), Mix(a.B));
    }

    /// Opens above the anchor (screen pixels), or in the corner by the clock without one.
    internal void Show(Rectangle at)
    {
        anchor = at;
        Dress();
        if (new WindowInteropHelper(window).Handle is var handle && handle != IntPtr.Zero) Skin.ApplyGlass(handle, anew: !window.IsVisible);
        placed = true;
        window.Show(); // the size in pixels needs the window's DPI
        Place();
#if DEBUG
        if (WorkForVerification != null) return;
#endif
        window.Activate();
    }

    void Place()
    {
        var dpi = VisualTreeHelper.GetDpi(window);
        double w = window.ActualWidth * dpi.DpiScaleX, h = window.ActualHeight * dpi.DpiScaleY, gap = Gap * dpi.DpiScaleY;
#if DEBUG
        if (WorkForVerification is { } trial) { PlacedForVerification = Above(trial, anchor, w, h, gap); return; }
#endif
        var screen = anchor.IsEmpty ? System.Windows.Forms.Screen.PrimaryScreen : System.Windows.Forms.Screen.FromRectangle(anchor);
        var to = Above(screen.WorkingArea, anchor, w, h, gap);
        WindowNative.SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero, (int)Math.Round(to.X), (int)Math.Round(to.Y), 0, 0, 0x0015); // no size, no z-order, no activate
    }

    /// Centred over the anchor and wholly inside the work area with the gap around it: its bottom stays above the taskbar.
    internal static Point Above(Rectangle work, Rectangle anchor, double width, double height, double gap)
    {
        double x = anchor.IsEmpty ? work.Right - width - gap : anchor.Left + anchor.Width / 2.0 - width / 2;
        double y = (anchor.IsEmpty ? work.Bottom : Math.Min(anchor.Top, work.Bottom)) - height - gap;
        return new(Math.Clamp(x, work.Left + gap, Math.Max(work.Left + gap, work.Right - width - gap)),
            Math.Clamp(y, work.Top + gap, Math.Max(work.Top + gap, work.Bottom - height - gap)));
    }

    [StructLayout(LayoutKind.Sequential)] struct Margins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref Margins margins);
}
