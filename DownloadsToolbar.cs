using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer;

// DL-49: the Downloads command row. Commands stay left and "At once" sits at the right end of the
// same row; when the window is too narrow for both, "At once" moves to a second line instead of clipping.
sealed class DownloadsCommandBar : Panel
{
    const double Gap = 12;

    protected override Size MeasureOverride(Size available)
    {
        if (InternalChildren.Count < 2) return default;
        UIElement left = InternalChildren[0], right = InternalChildren[1];
        var free = new Size(double.PositiveInfinity, available.Height);
        right.Measure(free);
        left.Measure(free);
        double rightW = right.DesiredSize.Width, leftSingleW = left.DesiredSize.Width;
        if (!double.IsInfinity(available.Width) && leftSingleW + Gap + rightW > available.Width)
        {
            left.Measure(new Size(available.Width, available.Height));
            right.Measure(new Size(available.Width, available.Height));
            return new Size(Math.Min(available.Width, Math.Max(left.DesiredSize.Width, right.DesiredSize.Width)),
                left.DesiredSize.Height + right.DesiredSize.Height);
        }
        double width = double.IsInfinity(available.Width) ? leftSingleW + Gap + rightW : available.Width;
        return new Size(width, Math.Max(left.DesiredSize.Height, right.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (InternalChildren.Count < 2) return final;
        UIElement left = InternalChildren[0], right = InternalChildren[1];
        var free = new Size(double.PositiveInfinity, final.Height);
        right.Measure(free);
        left.Measure(free);
        double rightW = right.DesiredSize.Width, leftSingleW = left.DesiredSize.Width;
        if (leftSingleW + Gap + rightW <= final.Width + 0.5)
        {
            double leftH = left.DesiredSize.Height, rightH = right.DesiredSize.Height;
            left.Arrange(new Rect(0, Math.Max(0, (final.Height - leftH) / 2), leftSingleW, leftH));
            right.Arrange(new Rect(final.Width - rightW, Math.Max(0, (final.Height - rightH) / 2), rightW, rightH));
        }
        else
        {
            left.Measure(new Size(final.Width, final.Height));
            right.Measure(new Size(final.Width, final.Height));
            double leftH = left.DesiredSize.Height, rightH = right.DesiredSize.Height;
            double rw = Math.Min(right.DesiredSize.Width, final.Width);
            left.Arrange(new Rect(0, 0, final.Width, leftH));
            right.Arrange(new Rect(Math.Max(0, final.Width - rw), leftH, rw, rightH));
        }
        return final;
    }
}

internal sealed partial class PerformancePanel
{
    DownloadsCommandBar downloadsToolbar;
    Button[] downloadsCommandButtons;

    // DL-49: icon-only command pills at the left, "At once" at the right.
    DownloadsCommandBar BuildDownloadsToolbar()
    {
        var left = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var commands = new List<Button>(9);

        Button Tool(string glyph, string name, string does, Func<Task> action, bool doubled = false)
        {
            var b = new Button().Does(does);
            NetworkSegment(b, glyph, null, name);
            if (doubled)
            {
                var pair = new StackPanel { Orientation = Orientation.Horizontal };
                pair.Children.Add(new TextBlock { Text = glyph, FontFamily = new("Segoe Fluent Icons"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
                pair.Children.Add(new TextBlock { Text = glyph, FontFamily = new("Segoe Fluent Icons"), FontSize = 13, Margin = new Thickness(-2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                b.Content = pair;
            }
            b.Click += async (_, _) => await RunDownloadsCommandAsync(action);
            commands.Add(b);
            return b;
        }

        void Pill(params Button[] buttons)
        {
            var pill = NetworkPill(buttons);
            pill.Margin = new Thickness(0, 0, 8, 4);
            left.Children.Add(pill);
        }

        Pill(
            Tool("\uE710", "Add", "submit", DownloadsAddAsync),
            Tool("\uE8E5", "Add torrent", "submit.file", DownloadsAddTorrentAsync));
        Pill(
            Tool("\uE769", "Pause", "pause", PauseSelectedAsync),
            Tool("\uE768", "Resume", "resume", ResumeSelectedAsync),
            Tool("\uE74D", "Remove", "cancel", () => DownloadsRemoveSelectedAsync(deleteFiles: false)));
        Pill(
            Tool("\uE769", "Pause all", "pause.all", () => DownloadsSimpleActionAsync(() => DownloadsClientInstance.PauseAllAsync()), doubled: true),
            Tool("\uE768", "Resume all", "resume.all", ResumeAllDownloadsAsync, doubled: true),
            Tool("\uEA99", "Clear finished", "clear_finished", ClearFinishedDownloadsAsync));
        downloadsDetailsToggle = Tool("\uE9F9", "Details", "window:details_pane", () => { ToggleDownloadDetails(); return Task.CompletedTask; });
        downloadsDetailsToggle.Tag = downloadsDetailsOpen ? "on" : null;
        Pill(downloadsDetailsToggle);

        downloadsAllow = new Button { Content = "Allow in Control D", Margin = new Thickness(0, 0, 8, 4), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 200, Visibility = Visibility.Collapsed };
        downloadsAllow.Does("allow_domain").SetResourceReference(StyleProperty, "Tab");
        downloadsAllow.Click += async (_, _) => await RunDownloadsCommandAsync(AllowBlockedDownloadAsync);
        left.Children.Add(downloadsAllow);

        var atOnce = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4), VerticalAlignment = VerticalAlignment.Center };
        var atOnceText = new TextBlock { Text = "At once", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        atOnceText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.B4BFCE");
        atOnce.Children.Add(atOnceText);
        atOnce.Children.Add(downloadsAtOnce = new(() => Task.Run(DownloadsClientInstance.ReadSettings), KeepDownloadsAtOnceAsync));

        downloadsCommandButtons = [.. commands];
        downloadsToolbar = new DownloadsCommandBar { Margin = new Thickness(0, 4, 0, 6) };
        downloadsToolbar.Children.Add(left);
        downloadsToolbar.Children.Add(atOnce);
        return downloadsToolbar;
    }

#if DEBUG
    internal Button[] DownloadsCommandsForVerification => downloadsCommandButtons;
    internal FrameworkElement DownloadsToolbarForVerification => downloadsToolbar;
#endif
}
