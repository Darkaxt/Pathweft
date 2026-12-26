using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer;

// DL-50: a plain left click on a cell's text copies its whole value without disturbing row selection.
internal sealed class ClickToCopy
{
#if DEBUG
    internal static Func<string, string> CopyForVerification;
    internal static ModifierKeys? ModifiersForVerification;
    internal static double? TextXForVerification;
    internal static string LastFeedbackForVerification { get; private set; }
#endif

    static Popup notePopup;
    static Border noteBorder;
    static TextBlock noteText;
    static DispatcherTimer noteTimer;

    readonly UIElement host;
    TextBlock pressed;
    Point pressPoint;

    ClickToCopy(UIElement host)
    {
        this.host = host;
        host.PreviewMouseLeftButtonDown += OnDown;
        host.PreviewMouseLeftButtonUp += OnUp;
    }

    internal static void Attach(UIElement host) => _ = new ClickToCopy(host);

    static ModifierKeys CurrentModifiers =>
#if DEBUG
        ModifiersForVerification ?? Keyboard.Modifiers;
#else
        Keyboard.Modifiers;
#endif

    void OnDown(object sender, MouseButtonEventArgs e)
    {
        pressed = null;
        if (e.ClickCount != 1) return;
        if ((CurrentModifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;
        var text = FindCopyableText(e.OriginalSource as DependencyObject, host);
        if (text == null || !OnText(text, e)) return;
        pressed = text;
        pressPoint = e.GetPosition(host);
    }

    void OnUp(object sender, MouseButtonEventArgs e)
    {
        var target = pressed;
        pressed = null;
        if (target == null) return;
        if ((CurrentModifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;
        var delta = e.GetPosition(host) - pressPoint;
        if (Math.Abs(delta.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(delta.Y) > SystemParameters.MinimumVerticalDragDistance)
            return;
        if (!ReferenceEquals(FindCopyableText(e.OriginalSource as DependencyObject, host), target)) return;

        string value = target.Text;
        if (string.IsNullOrWhiteSpace(value) || value.Trim() == "—") return;

#if DEBUG
        string error = CopyForVerification != null ? CopyForVerification(value) : ClipboardText.TrySet(value);
#else
        string error = ClipboardText.TrySet(value);
#endif
        ShowNote(target, error ?? "Copied", error != null);
    }

    // A cell's text block is as wide as its column: beside a short value there is nothing to copy.
    static bool OnText(TextBlock text, MouseEventArgs e)
    {
        double x = e.GetPosition(text).X;
#if DEBUG
        x = TextXForVerification ?? x;
#endif
        var measured = new FormattedText(text.Text, CultureInfo.CurrentCulture, text.FlowDirection,
            new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(text).PixelsPerDip);
        return x <= text.Padding.Left + measured.WidthIncludingTrailingWhitespace + 2;
    }

    static TextBlock FindCopyableText(DependencyObject origin, UIElement stopAt)
    {
        TextBlock found = null;
        for (var cur = origin; cur != null; cur = ParentOf(cur))
        {
            if (cur is GridViewColumnHeader or ButtonBase or TextBoxBase or Thumb or ScrollBar) return null;
            if (found == null && cur is TextBlock tb) found = tb;
            if (ReferenceEquals(cur, stopAt)) break;
        }
        return found;
    }

    static DependencyObject ParentOf(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    static void ShowNote(FrameworkElement target, string message, bool isError)
    {
#if DEBUG
        LastFeedbackForVerification = message;
#endif
        if (!target.IsLoaded || PresentationSource.FromVisual(target) == null) return;
        if (notePopup == null)
        {
            noteText = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 };
            noteBorder = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 4, 8, 4), BorderThickness = new Thickness(1), Child = noteText };
            noteBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceCard");
            notePopup = new Popup
            {
                Child = noteBorder,
                AllowsTransparency = true,
                StaysOpen = true,
                Focusable = false,
                IsHitTestVisible = false,
                Placement = PlacementMode.Top,
                VerticalOffset = -4
            };
            noteTimer = new DispatcherTimer();
            noteTimer.Tick += (_, _) => { noteTimer.Stop(); notePopup.IsOpen = false; };
        }
        noteText.Text = message;
        noteText.SetResourceReference(TextBlock.ForegroundProperty, isError ? "TransferWarn" : "Palette.E8EEF6");
        noteBorder.SetResourceReference(Border.BorderBrushProperty, isError ? "TransferWarn" : "Accent");
        notePopup.PlacementTarget = target;
        notePopup.IsOpen = false;
        notePopup.IsOpen = true;
        noteTimer.Stop();
        noteTimer.Interval = TimeSpan.FromMilliseconds(isError ? 2500 : 1200);
        noteTimer.Start();
    }
}
