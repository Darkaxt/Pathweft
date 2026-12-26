// AMB-30 (docs/AMBIENT.md): sliders and a time to type among a tile's choices.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using FileExplorer.Ambient;

namespace FileExplorer.Thermals;

internal sealed partial class QuickControlsWindow
{
    readonly Dictionary<string, (QuickControlLevel Level, int Value)> levelsWaiting = [];
    Task levelsSending = Task.CompletedTask;
    object openSource; // whose choices are open
    readonly Dictionary<string, int> levelsBefore = []; // where a level goes back to after 0
    bool pinned; // AMB-48: stays open beside other windows
    string shownChoices; // what the open choices say, to draw them again only when it has changed
    string said; // why the last change was refused, until the next one: the look once a second must not wipe it

    static TextBlock Words(string text)
    {
        var words = new TextBlock { Text = text, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        words.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        return words;
    }

    FrameworkElement LevelRow(QuickControlLevel level)
    {
        var name = Words(level.Label); name.Width = 98; name.Margin = new Thickness(2, 0, 8, 0); name.ToolTip = level.Label;
        var value = Words(level.Value + "%"); value.Width = 38; value.TextAlignment = TextAlignment.Right;
        var slider = new Slider { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 1, IsMoveToPointEnabled = true, Value = level.Value, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(slider, level.Label + " level");
        var mute = IconButton("\uEA80", level.Label + ": to 0 or back");
        void Mark(int now)
        {
            value.Text = now + "%";
            ((TextBlock)mute.Content).Text = now == 0 ? "\uE711" : "\uEA80"; // a cross while it is dark
            mute.ToolTip = now == 0 ? $"Back to {levelsBefore.GetValueOrDefault(level.Id, 100)}%" : "Turn to 0";
            if (now > 0) levelsBefore[level.Id] = now;
        }
        Mark(level.Value);
        mute.Click += (_, _) => slider.Value = slider.Value > 0 ? 0 : levelsBefore.GetValueOrDefault(level.Id, 100);
        slider.PreviewMouseWheel += (_, e) => { slider.Value += e.Delta > 0 ? 2 : -2; e.Handled = true; };
        slider.ValueChanged += (_, e) =>
        {
            int now = (int)Math.Round(e.NewValue);
            Mark(now);
            levelsWaiting[level.Id] = (level, now);
            if (levelsSending.IsCompleted) levelsSending = SendLevelsAsync();
        };
        DockPanel.SetDock(mute, Dock.Left); DockPanel.SetDock(name, Dock.Left); DockPanel.SetDock(value, Dock.Right);
        return new DockPanel { Margin = new Thickness(0, 2, 10, 2), Children = { mute, name, value, slider } };
    }

    /// One request at a time, each with the newest level of its light. After a refusal the sliders go back to what is true.
    async Task SendLevelsAsync()
    {
        while (levelsWaiting.Count > 0)
        {
            var (id, (level, value)) = levelsWaiting.First();
            levelsWaiting.Remove(id);
            said = null;
            try { await level.SetAsync(value); }
            catch (InvalidOperationException error)
            {
                levelsWaiting.Clear();
                await RefreshAsync();
                if (activeChevronTileId != null) Render();
                Say(error.Message);
            }
        }
    }

    /// What the open choices show: a level, a mark or a state that was changed elsewhere is drawn again.
    static string Shape(QuickControlTile tile) => string.Join("|", (tile.Levels ?? []).Select(l => l.Id + l.Label + l.Value).Concat((tile.Choices ?? []).Select(c => c.Id + c.Label + c.Selected)).Append(tile.Says));

    /// Nobody is dragging, typing or waiting for a change in them.
    bool ChoicesAtRest => levelsWaiting.Count == 0 && levelsSending.IsCompleted && !busy && !bodyHost.IsKeyboardFocusWithin && Mouse.LeftButton == MouseButtonState.Released;

    void Pin()
    {
        pinned = !pinned;
        ((TextBlock)pinButton.Content).Text = pinned ? "\uE77A" : "\uE718";
        pinButton.ToolTip = pinned ? "Close with the next click elsewhere" : "Keep open";
        AutomationProperties.SetName(pinButton, pinned ? "Unpin quick controls" : "Keep quick controls open");
    }

    FrameworkElement TimeRow(QuickControlTime time)
    {
        var mark = Icon("\uE73E", 12); mark.Width = 22; mark.Visibility = time.Selected ? Visibility.Visible : Visibility.Hidden;
        var name = Words(time.Label); name.Margin = new Thickness(0, 0, 10, 0);
        var box = new TextBox { Width = 136, Text = AmbientTime.Start(DateTime.Now), VerticalAlignment = VerticalAlignment.Center };
        box.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(box, time.Label + ": time, or date and time");
        var set = new Button { Content = "Set", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        set.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(set, time.Label + ": set");
        void Apply()
        {
            if (AmbientTime.Until(box.Text, DateTime.Now) is { } until) _ = RunTileActionAsync(cancel => time.ApplyAsync(until, cancel));
            else Say(AmbientTime.Refused(box.Text.Trim()));
        }
        set.Click += (_, _) => Apply();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Apply(); } };
        return new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 3, 10, 3), Children = { mark, name, box, set } };
    }

    void Say(string text)
    {
        statusText.Text = said = text;
        statusText.Visibility = Visibility.Visible;
    }
}
