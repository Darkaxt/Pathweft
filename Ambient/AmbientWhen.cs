// AMB-43, AMB-55 (docs/AMBILIGHT-PARITY.md): a day from a calendar, with its weekday, and a time, for "keep awake until". After the date
// and time field of OfficeAwakePanel.inc of https://github.com/Darkaxt/OpenRGB-Ambient at 2fb7f47.
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace FileExplorer.Ambient;

internal sealed class AmbientWhen : StackPanel
{
    readonly Button day;
    readonly TextBox time = new TextBox { Width = 62, Margin = new(8, 0, 0, 0), TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center }.Styled(true);
    readonly Popup calendar = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom, VerticalOffset = 4 };
    readonly UniformGrid days = new() { Columns = 7, Margin = new(0, 6, 0, 0) };
    readonly TextBlock month = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    DateTime chosen, page;

    /// Enter in one of its fields.
    internal event Action Entered;

    internal AmbientWhen(DateTime start)
    {
        Orientation = Orientation.Horizontal;
        chosen = start.Date;
        day = Command("", "Day", () => { page = First(chosen); ShowMonth(); calendar.IsOpen = !calendar.IsOpen; });
        day.MinWidth = 150;
        day.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Up or Key.Down)) return;
            Choose(chosen.AddDays(e.Key == Key.Up ? 1 : -1));
            e.Handled = true;
        };
        AutomationProperties.SetName(time, "Time");
        time.Text = start.ToString("t", CultureInfo.CurrentCulture);
        time.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Entered?.Invoke(); e.Handled = true; } };
        Children.Add(day);
        Children.Add(AmbientSteps.Beside(time, "Time", Step));

        var back = Command("\u2039", "The month before", () => { page = page.AddMonths(-1); ShowMonth(); });
        var on = Command("\u203A", "The month after", () => { page = page.AddMonths(1); ShowMonth(); });
        month.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        DockPanel.SetDock(back, Dock.Left); DockPanel.SetDock(on, Dock.Right);
        var card = new Border { Padding = new(10), CornerRadius = new(8), BorderThickness = new(1), Child = new StackPanel { Width = 252, Children = { new DockPanel { Children = { back, on, month } }, days } } };
        card.SetResourceReference(Border.BackgroundProperty, "Palette.1C2029");
        card.SetResourceReference(Border.BorderBrushProperty, "Palette.2EFFFFFF");
        calendar.PlacementTarget = day;
        calendar.Child = card;
        Choose(chosen);
    }

    static Button Command(string text, string name, Action run)
    {
        var button = new Button { Content = text, MinHeight = 28, Padding = new(8, 3, 8, 3) };
        button.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => run();
        return button;
    }

    static DateTime First(DateTime of) => new(of.Year, of.Month, 1);

    void Choose(DateTime next)
    {
        if (next.Date < DateTime.Today || next.Year > DateTime.Today.Year + 50) return;
        chosen = next.Date;
        day.Content = chosen.ToString("ddd d MMM yyyy", CultureInfo.CurrentCulture) + " \u25BE";
        AutomationProperties.SetName(day, "Day: " + chosen.ToString("D", CultureInfo.CurrentCulture));
    }

    void ShowMonth()
    {
        var culture = CultureInfo.CurrentCulture.DateTimeFormat;
        month.Text = page.ToString("Y", CultureInfo.CurrentCulture);
        days.Children.Clear();
        for (int i = 0; i < 7; i++)
        {
            var name = new TextBlock { Text = culture.ShortestDayNames[((int)culture.FirstDayOfWeek + i) % 7], FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 0, 0, 4) };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            days.Children.Add(name);
        }
        for (int i = ((int)page.DayOfWeek - (int)culture.FirstDayOfWeek + 7) % 7; i > 0; i--) days.Children.Add(new Border());
        for (var each = page; each.Month == page.Month; each = each.AddDays(1))
        {
            var at = each;
            var button = Command(each.Day.ToString(CultureInfo.CurrentCulture), each.ToString("D", CultureInfo.CurrentCulture), () => { Choose(at); calendar.IsOpen = false; day.Focus(); });
            button.Padding = new(0);
            button.IsEnabled = each >= DateTime.Today;
            button.Tag = each == chosen ? "on" : null;
            days.Children.Add(button);
        }
    }

    /// The hour while the cursor stands before the colon, else the minute.
    void Step(int by) => Step(time, by, "t");

    /// The hour while the caret is in it, else the minute.
    internal static void Step(TextBox time, int by, string format)
    {
        if (AmbientTime.Clock(time.Text.Trim()) is not { } now) return;
        int split = time.Text.IndexOfAny([':', '.']), at = time.CaretIndex;
        var next = DateTime.Today + now + (split >= 0 && at <= split ? TimeSpan.FromHours(by) : TimeSpan.FromMinutes(by));
        time.Text = next.ToString(format, CultureInfo.CurrentCulture);
        time.CaretIndex = Math.Min(at, time.Text.Length);
    }

    /// Its calendar is open.
    internal bool Choosing => calendar.IsOpen;

    /// Null, and why: it is no time, or one that is over.
    internal DateTime? Read(out string why)
    {
        why = null;
        if (AmbientTime.Clock(time.Text.Trim()) is not { } clock) { why = $"\u201C{time.Text.Trim()}\u201D is not a time. Write it as {DateTime.Today.AddHours(18.5):t}."; return null; }
        if (chosen + clock is var at && at > DateTime.Now) return at;
        why = $"{chosen + clock:g} is over. Choose a later time or another day.";
        return null;
    }

    /// The end that is set, else exactly one hour from now.
    internal static DateTime Start(AmbientAwake awake) => awake.Until is { } end && end > DateTime.Now ? end : DateTime.Now.AddHours(1);

#if DEBUG
    /// Answers in place of the window.
    internal static Func<AmbientAwake, DateTime?> AskForVerification;
    /// Is given the window's field, its button and its line for a refusal, instead of showing them.
    internal static Func<AmbientWhen, Func<Task>, Func<string>, Task> DialogForVerification;

    /// Waits as an open window does.
    static void Wait(Task until)
    {
        var frame = new DispatcherFrame();
        until.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        until.GetAwaiter().GetResult();
    }
    internal string DayForVerification => (string)day.Content;
    internal TextBox TimeForVerification => time;
    internal Button[] DaysForVerification(DateTime of) { page = First(of); ShowMonth(); return [.. days.Children.OfType<Button>()]; }
    internal void StepForVerification(int by) => Step(by);
#endif

    internal static Task KeepAsync(AmbientClient client, DateTime until) => client.AwakeAsync("expiration", until: new DateTimeOffset(until).ToUnixTimeMilliseconds());

    /// take: hands the time to the light program; an InvalidOperationException is its refusal. False: it was not asked for after all.
    /// A time that cannot be, or is refused, is said, and can be corrected.
    internal static bool Ask(Window owner, AmbientAwake awake, Func<DateTime, Task> take)
    {
        bool taken = false;
        async Task Take(DateTime at) { await take(at); taken = true; }
#if DEBUG
        if (AskForVerification != null)
        {
            if (AskForVerification(awake) is { } at) Wait(Take(at));
            return taken;
        }
#endif
        var window = Build(owner, awake, out var field, Take);
        if (window == null) return taken; // a check has answered
        window.Loaded += (_, _) => { field.time.Focus(); field.time.SelectAll(); };
        window.ShowDialog();
        return taken;
    }

    /// The month of the chosen day, as the calendar shows it.
    internal FrameworkElement Month()
    {
        page = First(chosen);
        ShowMonth();
        var card = (FrameworkElement)calendar.Child;
        card.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        card.Arrange(new(card.DesiredSize));
        return card;
    }

    /// The window that asks. It stays open until take has accepted what was chosen.
    internal static Window Build(Window owner, AmbientAwake awake, out AmbientWhen asked, Func<DateTime, Task> take = null)
    {
        var field = asked = new AmbientWhen(Start(awake));
        var said = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        said.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        var window = new Window
        {
            Owner = owner, Title = "Keep awake", Width = 380, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Background = System.Windows.Media.Brushes.Transparent,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen, FontFamily = new("Segoe UI Variable Text, Segoe UI"), FontSize = 12,
        };
        window.SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6");
        Button cancel = Command("Cancel", "Cancel", window.Close), ok = null;
        bool sending = false, closed = false;
        window.Closed += (_, _) => closed = true;
        void Say(string why) => (said.Text, said.Visibility) = (why ?? "", why == null ? Visibility.Collapsed : Visibility.Visible);
        async Task TakeAsync()
        {
            if (sending) return;
            var answer = field.Read(out string why);
            Say(why);
            if (answer is not { } at) return;
            sending = true;
            field.IsEnabled = ok.IsEnabled = false;
            try { if (take != null) await take(at); }
            catch (InvalidOperationException error) { why = error.Message; }
            finally { sending = false; field.IsEnabled = ok.IsEnabled = true; }
            if (closed) return; // Cancel while it was on its way
            if (why == null) { window.Close(); return; }
            Say(why);
            field.time.Focus();
        }
        field.Entered += () => _ = TakeAsync();
        ok = Command("Keep awake", "Keep awake", () => _ = TakeAsync());
        cancel.IsCancel = true; ok.Tag = "on"; ok.Margin = new(6, 0, 0, 0);
        var root = new Grid
        {
            Background = MainWindow.Tint(),
            Children =
            {
                new StackPanel
                {
                    Margin = (Thickness)Application.Current.FindResource("AuxiliaryMargin"),
                    Children =
                    {
                        new TextBlock { Text = "Keep the PC awake until", FontSize = 14, Margin = new(0, 0, 0, 10) }, field, said,
                        new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 16, 0, 0), Children = { cancel, ok } },
                    },
                },
            },
        };
        window.Content = root;
#if DEBUG
        HiddenTrialPresentation.Prepare(window);
        if (DialogForVerification != null) { Wait(DialogForVerification(field, TakeAsync, () => said.Text)); return null; }
#endif
        AuxiliaryWindows.Prepare(window, root);
        window.SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(window);
        return window;
    }
}
