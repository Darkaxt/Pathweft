using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// MAINT-104: Boot times under Maintenance > Startup (moved from the performance pages' boot diagnostics).
// One bar per recent Windows start, seconds to the desktop, newest on the right; the line under the bars
// describes the selected start: when, how long to the desktop, when it settled, startup apps and what slowed it.
// Windows keeps this log for administrators, so it is read read-only through the administrator session.
sealed class BootTimesView : StackPanel
{
    readonly BootBars bars = new() { Height = 92, Margin = new(0, 4, 0, 4) };
    readonly TextBlock heading = new() { Text = "Boot times", FontSize = 12, FontWeight = FontWeights.SemiBold };
    readonly TextBlock line = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    List<Boot> boots;
    DateTimeOffset readAt;
    Task reading = Task.CompletedTask;

    internal BootTimesView()
    {
        Margin = new(0, 8, 0, 10);
        Visibility = Visibility.Collapsed;
        line.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetName(bars, "Boot times");
        Children.Add(heading); Children.Add(bars); Children.Add(line);
        bars.SelectionChanged += Describe;
    }

    internal string Text => line.Text;
    internal int Bars => bars.Count;

    /// Shows the boots; read once, again after ten minutes. Without the administrator session one line says how to get them.
    internal Task Show(CancellationToken cancel)
    {
        Visibility = Visibility.Visible;
        if (boots != null && DateTimeOffset.UtcNow - readAt < TimeSpan.FromMinutes(10) || !reading.IsCompleted) return reading;
#if DEBUG
        // Test runs never read this PC's boot log; they hand in fixture boots.
        if (Environment.GetEnvironmentVariable("PATHWEFT_SPECIALIST_SCENARIO") != null && boots == null) { Set(null, "Boot times need the administrator session (Use administrator access)."); return reading; }
#endif
        if (!AdministratorSession.Available) { Set(null, "Boot times need the administrator session (Use administrator access)."); return reading; }
        return reading = Read(cancel);
    }

    internal void Hide() => Visibility = Visibility.Collapsed;

    async Task Read(CancellationToken cancel)
    {
        line.Text = "Reading boot times…";
        var notes = new List<string>();
        try
        {
            var read = await ElevatedReads.Boots(notes, cancel);
            if (read == null) Set(null, notes.FirstOrDefault() ?? "Boot times need the administrator session (Use administrator access).");
            else { readAt = DateTimeOffset.UtcNow; Set(read, null); }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }

    internal void Set(List<Boot> value, string message)
    {
        boots = value;
        var shown = (value ?? []).Where(x => x.StartUtc != DateTime.MinValue).OrderBy(x => x.StartUtc).TakeLast(30).ToArray();
        bars.Set(shown);
        bars.Visibility = shown.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (shown.Length == 0) line.Text = message ?? "Windows has no boot times recorded yet.";
        else Describe();
    }

    void Describe()
    {
        if (bars.Selected is not { } boot) return;
        string Seconds(double value) => value.ToString(value < 100 ? "0.#" : "0", CultureInfo.CurrentCulture) + " s";
        string text = $"{boot.StartUtc.ToLocalTime():g} · {Seconds(boot.DesktopSeconds)} to the desktop";
        if (boot.Seconds > boot.DesktopSeconds) text += $" · settled after {Seconds(boot.Seconds)}";
        text += $" · {boot.StartupApps:N0} startup apps";
        var slow = boot.SlowedBy ?? [];
        text += slow.Count == 0 ? " · nothing slowed it" : " · slowed by " + string.Join(", ", slow.Take(5).Select(x => $"{x.Name} +{Seconds(x.ExtraSeconds)}")) + (slow.Count > 5 ? $" and {slow.Count - 5} more" : "");
        line.Text = text;
        AutomationProperties.SetHelpText(bars, text);
    }

#if DEBUG
    internal (int Bars, string Text) ForVerification(List<Boot> fixture) { Visibility = Visibility.Visible; Set(fixture, null); return (bars.Count, line.Text); }
    internal string SelectForVerification(int index) { bars.Select(index); return line.Text; }
#endif

    // The bars: the newest on the right, selectable by click and the arrow keys; a start well over the
    // usual (half as long again as the median) is drawn in the caution colour.
    sealed class BootBars : FrameworkElement
    {
        Boot[] items = [];
        int selected = -1;
        internal event Action SelectionChanged;
        internal int Count => items.Length;
        internal Boot Selected => selected >= 0 && selected < items.Length ? items[selected] : null;

        internal BootBars() { Focusable = true; FocusVisualStyle = null; Cursor = Cursors.Hand; }

        internal void Set(Boot[] value) { items = value; selected = value.Length - 1; InvalidateVisual(); }
        internal void Select(int index) { if (items.Length == 0) return; selected = Math.Clamp(index, 0, items.Length - 1); InvalidateVisual(); SelectionChanged?.Invoke(); }

        double Slot => items.Length == 0 ? 0 : ActualWidth / Math.Max(items.Length, 10);

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            double slot = Slot;
            if (slot > 0) Select((int)((e.GetPosition(this).X - (ActualWidth - slot * items.Length)) / slot));
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int next = e.Key switch { Key.Left => selected - 1, Key.Right => selected + 1, Key.Home => 0, Key.End => items.Length - 1, _ => int.MinValue };
            if (next != int.MinValue) { Select(next); e.Handled = true; }
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (items.Length == 0) return;
            var accent = TryFindResource("Accent") as Brush ?? Brushes.SteelBlue;
            var warn = TryFindResource("TransferWarn") as Brush ?? Brushes.Orange;
            var muted = TryFindResource("Muted") as Brush ?? Brushes.Gray;
            double max = Math.Max(1, items.Max(x => x.DesktopSeconds));
            double median = items.Select(x => x.DesktopSeconds).OrderBy(x => x).ElementAt(items.Length / 2);
            double slot = Slot, left = ActualWidth - slot * items.Length, top = 14, height = Math.Max(10, ActualHeight - top - 2);
            var label = new FormattedText($"{max:0} s", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(label, new Point(0, 0));
            dc.DrawLine(new Pen(muted, 0.5) { DashStyle = DashStyles.Dot }, new Point(0, top), new Point(ActualWidth, top));
            for (int i = 0; i < items.Length; i++)
            {
                double h = Math.Max(2, items[i].DesktopSeconds / max * height);
                var brush = items[i].DesktopSeconds > median * 1.5 ? warn : accent;
                var rect = new Rect(left + i * slot + slot * 0.15, top + height - h, Math.Max(2, slot * 0.7), h);
                dc.PushOpacity(i == selected ? 1 : 0.45);
                dc.DrawRoundedRectangle(brush, null, rect, 2, 2);
                dc.Pop();
                if (i == selected && IsKeyboardFocused) dc.DrawRectangle(null, new Pen(brush, 1), new Rect(rect.X - 2, top - 1, rect.Width + 4, height + 2));
            }
        }
    }
}
