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
    internal static Point? TextPointForVerification;
    internal static Point? HostPointForVerification;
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
        host.PreviewMouseMove += OnMove;
        host.PreviewMouseLeftButtonUp += OnUp;
    }

    internal static void Attach(UIElement host) => _ = new ClickToCopy(host);

    static ModifierKeys CurrentModifiers =>
#if DEBUG
        ModifiersForVerification ?? Keyboard.Modifiers;
#else
        Keyboard.Modifiers;
#endif

    Point HostPoint(MouseEventArgs e)
    {
#if DEBUG
        if (HostPointForVerification is { } p) return p;
#endif
        return e.GetPosition(host);
    }

    void OnDown(object sender, MouseButtonEventArgs e)
    {
        pressed = null;
        if (e.ClickCount != 1) return;
        if ((CurrentModifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;
        var text = FindCopyableText(e.OriginalSource as DependencyObject, host);
        if (text == null || !OnText(text, e)) return;
        pressed = text;
        pressPoint = HostPoint(e);
    }

    // #514: cancel for good once a drag passes the threshold or Ctrl/Shift is seen during the press.
    void OnMove(object sender, MouseEventArgs e)
    {
        if (pressed == null) return;
        if ((CurrentModifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) { pressed = null; return; }
        var delta = HostPoint(e) - pressPoint;
        if (Math.Abs(delta.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(delta.Y) > SystemParameters.MinimumVerticalDragDistance)
            pressed = null;
    }

    void OnUp(object sender, MouseButtonEventArgs e)
    {
        var target = pressed;
        pressed = null;
        if (target == null) return;
        if ((CurrentModifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;
        var delta = HostPoint(e) - pressPoint;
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

    // #515: a wrapped or plain text counts as hit only where the laid-out line at the pointer has text;
    // a shortened single-line text that fills its cell counts to its edge (the "…" included).
    static bool OnText(TextBlock text, MouseEventArgs e)
    {
        Point point = e.GetPosition(text);
#if DEBUG
        if (TextPointForVerification is { } p) point = p;
        else if (TextXForVerification is { } x) point = new Point(x, text.ActualHeight / 2);
#endif
        // On the text means within one character of the nearest character of the line at the pointer.
        if (text.GetPositionFromPoint(point, true) is { } near)
        {
            var edge = near.GetCharacterRect(near.LogicalDirection);
            if (!edge.IsEmpty && Math.Abs(point.X - edge.X) <= text.FontSize && point.Y >= edge.Top - 1 && point.Y <= edge.Bottom + 1) return true;
        }
        if (text.TextTrimming != TextTrimming.None && text.TextWrapping == TextWrapping.NoWrap
            && point.X >= 0 && point.X <= text.ActualWidth && point.Y >= 0 && point.Y <= text.ActualHeight)
        {
            var measured = new FormattedText(text.Text, CultureInfo.CurrentCulture, text.FlowDirection,
                new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(text).PixelsPerDip);
            if (text.Padding.Left + measured.WidthIncludingTrailingWhitespace > text.ActualWidth) return true;
        }
        return false;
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
