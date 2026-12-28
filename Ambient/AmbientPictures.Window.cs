// AMB-61 (docs/AMBILIGHT-PARITY.md, "Export"): what the picture run needs of the main window.
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using FileExplorer.Ambient;

namespace FileExplorer;

public partial class MainWindow
{
    /// The window with the Lights page, begun as at sign-in, so it never comes in front. hide: puts it where nobody sees it.
    internal async Task<AmbientPage> OpenForPicturesAsync(Action<Window> hide)
    {
        var drawn = new TaskCompletionSource();
        ContentRendered += (_, _) => drawn.TrySetResult();
        PrepareHiddenStart();
        Show();
        await drawn.Task;
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        hide(this);
        Show();
        await ModeClick(SpecialMode.Lights);
        return lightsPage;
    }

    internal System.Windows.Forms.ContextMenuStrip TrayForPictures()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip { ShowImageMargin = false };
        TrayMenu(menu);
        return menu;
    }

    /// Minimise, maximise and close: where they are, how they are read out, and what Windows is told is there.
    internal JsonArray CaptionForPictures()
    {
        const int Client = 1, Minimise = 8, Maximise = 9, Close = 20;
        var handle = new WindowInteropHelper(this).Handle;
        return new([.. CaptionButtons.Children.OfType<Button>().Where(b => b != HistoryButton).Select(button =>
        {
            var at = button.TranslatePoint(new(), (FrameworkElement)Content);
            var middle = button.PointToScreen(new(button.ActualWidth / 2, button.ActualHeight / 2));
            int place = unchecked(((int)middle.Y << 16) | ((int)middle.X & 0xFFFF)), told = (int)SendMessage(handle, WM_NCHITTEST, IntPtr.Zero, place);
            return (JsonNode)new JsonObject
            {
                ["name"] = button.Name is { Length: > 0 } name ? name : AutomationProperties.GetName(button), ["accessible_name"] = AutomationProperties.GetName(button),
                ["x"] = Math.Round(at.X, 1), ["y"] = Math.Round(at.Y, 1), ["width"] = button.ActualWidth, ["height"] = button.ActualHeight,
                ["hit"] = told, ["hit_name"] = told switch { Client => "client", Minimise => "minimise", Maximise => "maximise", Close => "close", HTCAPTION => "caption", _ => "other" },
            };
        })]);
    }
}
