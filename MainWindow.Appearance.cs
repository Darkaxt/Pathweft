using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace FileExplorer;

public partial class MainWindow : Window
{
    // Acrylic behind the whole window (Branding → Aplicatii, WPF section).
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref Margins m);
    struct Margins { public int L, R, T, B; }
    [DllImport("user32.dll")] static extern uint SendInput(uint count, byte[] inputs, int size);

    public static void ApplyAcrylic(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        // Default is opaque black: partial-alpha pixels would be composed over it and look muddy.
        HwndSource.FromHwnd(hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;
        var m = new Margins { L = -1, R = -1, T = -1, B = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref m);
        int dark = Appearance.Light ? 0 : 1, backdrop = Appearance.Native ? 1 : Settings.Backdrop;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));     // dark title bar
        DwmSetWindowAttribute(hwnd, 38, ref backdrop, sizeof(int)); // DWMWA_SYSTEMBACKDROP_TYPE: 1 none, 2 mica, 3 acrylic
        w.Activated+=Appearance.FrameActivityChanged;
        w.Deactivated+=Appearance.FrameActivityChanged;
        Appearance.ApplyFrame(w,w.IsActive);
    }

    // Sync apps announce status changes through SHChangeNotify ("this item's icon changed"), which is

    // Appearance lives in Settings; this applies it to a window.
    /// The background picture, read once per path: the opacity slider re-applies the appearance on
    /// every step. Decoded at most 2560 px wide, enough for a window and far less memory than a photo.
    static string bgPath;
    static ImageSource bgImage;
    static ImageSource BackgroundPicture(string path)
    {
        if (path == bgPath) return bgImage;
        bgPath = path; bgImage = null;
        if (path == "" || !File.Exists(path)) return null;
        try
        {
            var b = new System.Windows.Media.Imaging.BitmapImage();
            b.BeginInit();
            b.UriSource = new Uri(path);
            b.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; // the file is not kept open
            b.DecodePixelWidth = 2560;
            b.EndInit();
            b.Freeze();
            bgImage = b;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException) { } // not a picture after all
        return bgImage;
    }

    public static Brush Tint() => Appearance.WindowBrush();

    public static void SetBackdrop(Window w)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == IntPtr.Zero) return;
        int b = Appearance.Native ? 1 : Settings.Backdrop;
        DwmSetWindowAttribute(h, 38, ref b, sizeof(int));
        int dark = Appearance.Light ? 0 : 1;
        DwmSetWindowAttribute(h, 20, ref dark, sizeof(int));
        Appearance.ApplyFrame(w,w.IsActive);
    }

    public void ApplyAppearance()
    {
        Appearance.Apply();
        Root.Background = Tint();
        SidebarPanel.Background=Appearance.Native?Brushes.Transparent:Hex("#40000000");
        UpdateSidebarFade();
        SetBackdrop(this);
        Application.Current.Resources["ItemTips"] = Settings.ItemTips; // the rows' tooltips (App.xaml)
        if (quick != null) SetBackdrop(quick);
        EditorWindow.AccentChanged();
        ApplyAccent();
        Application.Current.Resources["RowPad"] = new Thickness(4, Settings.RowPad, 4, Settings.RowPad);
        // Scaling the whole window rather than each font: sizes are set in many places, and icons,
        // rows and buttons have to grow with the text or it gets clipped.
        Root.LayoutTransform = Settings.TextScale > 1 ? new ScaleTransform(Settings.TextScale, Settings.TextScale) : null;
        SidebarPanel.LayoutTransform = Settings.SidebarScale != 1 ? new ScaleTransform(Settings.SidebarScale, Settings.SidebarScale) : null;
        Left.ApplyScales(); Right.ApplyScales();
        Left.RefreshAppearance(); Right.RefreshAppearance();
        ApplyPreviewAppearance();
        UpdateCommandStates();
        ApplyArchiveAppearance();
        BgImage.Source = BackgroundPicture(Settings.BackgroundImage);
        BgLayer.Visibility = !Appearance.Native && BgImage.Source != null ? Visibility.Visible : Visibility.Collapsed;
        BgLayer.Opacity = Settings.ImageOpacity / 100;
        // a blur fades towards transparent at the picture's edges, so the picture is made larger by
        // the radius and the overflow clipped
        BgImage.Effect = Settings.ImageBlur > 0 ? new System.Windows.Media.Effects.BlurEffect { Radius = Settings.ImageBlur, KernelType = System.Windows.Media.Effects.KernelType.Gaussian } : null;
        BgImage.Margin = new Thickness(-Settings.ImageBlur);
        BgShade.Fill = Settings.ImageBrightness < 0 ? Brushes.Black : Brushes.White;
        BgShade.Opacity = Math.Abs(Settings.ImageBrightness) / 100;
        // the pane edge is painted by hand, so a new accent has to be painted on by hand
        Left.SetActive(active == Left); Right.SetActive(active == Right);
    }

    /// Replaces the four accent brushes, at their four transparencies. WPF freezes brushes declared in
    /// XAML, so the colour cannot be changed in place — the resource itself is swapped, and everything
    /// that asks for it with a DynamicResource repaints. Selection, bars, the active pane's edge.
    public static void ApplyAccent()
    {
        var c = AccentColor;
        Shade("Accent", 0xFF); Shade("AccentEdge", 0xA6); Shade("AccentSoft", 0x45);
        var (fill, text) = Appearance.Selection(c);
        Put("AccentSelect", fill); Put("AccentSelectText", text);
        void Shade(string key, byte alpha)
        {
            // "Accent" itself is the solid fill for bars and must stay opaque; the tints follow the slider.
            if (key != "Accent") alpha = (byte)Math.Clamp(alpha * Settings.AccentStrength, 12, 255);
            Put(key, Color.FromArgb(alpha, c.R, c.G, c.B));
        }
        static void Put(string key, Color color)
        {
            Appearance.SetBrush(key,color);
        }
    }

    /// The selection fill and the text on it. The fill is the accent tint laid on a dark ground (#181A20) and
    /// opaque: a see-through one took on whatever the glass showed behind it, and over a bright wallpaper the
    /// selected name washed out. The ground was the panes' surface (#2C2E35) until 1.0.38; on it the default
    /// accent gave a mid blue (#3A5990, 6.97:1) on which white still read as grey. The text is white, or black
    /// where black reads better (a light accent at a high strength); one of the two always reaches 4.5:1 (WCAG AA).
    internal static (Color Fill, Color Text) Selection(Color accent, double strength)
    {
        double a = Math.Clamp(0x73 * strength, 12, 255) / 255;
        byte Mix(byte x, byte ground) => (byte)Math.Round(x * a + ground * (1 - a));
        var fill = Color.FromRgb(Mix(accent.R, 0x18), Mix(accent.G, 0x1A), Mix(accent.B, 0x20));
        return (fill, Contrast(Colors.White, fill) >= Contrast(Colors.Black, fill) ? Colors.White : Colors.Black);
    }

    /// WCAG contrast ratio of two opaque colours, 1 to 21.
    internal static double Contrast(Color x, Color y)
    {
        static double Lum(Color c)
        {
            static double Lin(byte v) { var s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        }
        double lx = Lum(x), ly = Lum(y);
        return (Math.Max(lx, ly) + 0.05) / (Math.Min(lx, ly) + 0.05);
    }

    public static Color AccentColor => Appearance.Accent;

}
