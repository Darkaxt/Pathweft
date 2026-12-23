#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace FileExplorer;

// Pictures of what the scenarios build, for looking at only: nothing is drawn without PATHWEFT_NETWORK_CAPTURE.
public partial class MainWindow
{
    /// An element that is in no window, laid out at a width and drawn at its whole height.
    static void LoosePicture(FrameworkElement view, int width, string name)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE"))) return;
        view.Measure(new Size(width, double.PositiveInfinity));
        view.Arrange(new Rect(new Size(width, Math.Max(1, view.DesiredSize.Height))));
        view.UpdateLayout();
        LaptopPicture(view, width, (int)Math.Ceiling(Math.Max(1, view.ActualHeight)), name);
    }

    /// A Settings page at its whole height, not only the part the window shows.
    internal static void WholePagePicture(SettingsWindow settings, string name)
    {
        if (settings.CategoryScroll.Content is not FrameworkElement page || page.ActualHeight < 1) return;
        settings.CategoryScroll.ScrollToTop();
        settings.UpdateLayout();
        LaptopPicture(page, (int)Math.Ceiling(settings.CategoryScroll.ViewportWidth), (int)Math.Ceiling(settings.CategoryScroll.ExtentHeight), name);
    }
}
#endif
