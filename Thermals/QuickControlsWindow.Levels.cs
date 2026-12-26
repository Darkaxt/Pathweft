// AMB-30 (docs/AMBIENT.md): sliders and a time to type among a tile's choices.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace FileExplorer.Thermals;

internal sealed partial class QuickControlsWindow
{
    readonly Dictionary<string, (QuickControlLevel Level, int Value)> levelsWaiting = [];
    Task levelsSending = Task.CompletedTask;
    object openSource; // whose choices are open
    string said; // why the last change was refused, until the next one: the look once a second must not wipe it

    static TextBlock Words(string text)
    {
        var words = new TextBlock { Text = text, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        words.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        return words;
    }

    FrameworkElement LevelRow(QuickControlLevel level)
    {
        var name = Words(level.Label); name.Width = 104; name.Margin = new Thickness(0, 0, 10, 0); name.ToolTip = level.Label;
        var value = Words(level.Value.ToString()); value.Width = 30; value.TextAlignment = TextAlignment.Right;
        var slider = new Slider { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 1, IsMoveToPointEnabled = true, Value = level.Value, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(slider, level.Label + " level");
        slider.ValueChanged += (_, e) =>
        {
            int now = (int)Math.Round(e.NewValue);
            value.Text = now.ToString();
            levelsWaiting[level.Id] = (level, now);
            if (levelsSending.IsCompleted) levelsSending = SendLevelsAsync();
        };
        DockPanel.SetDock(name, Dock.Left); DockPanel.SetDock(value, Dock.Right);
        return new DockPanel { Margin = new Thickness(8, 7, 10, 7), Children = { name, value, slider } };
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

    FrameworkElement TimeRow(QuickControlTime time)
    {
        var mark = Icon("\uE73E", 12); mark.Width = 22; mark.Visibility = time.Selected ? Visibility.Visible : Visibility.Hidden;
        var name = Words(time.Label); name.Margin = new Thickness(0, 0, 10, 0);
        var box = new TextBox { Width = 76, Text = DateTime.Today.AddHours(DateTime.Now.AddMinutes(30).Hour + 1).ToString("t"), VerticalAlignment = VerticalAlignment.Center };
        box.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(box, time.Label + ": time");
        var set = new Button { Content = "Set", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        set.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(set, time.Label + ": set");
        void Apply()
        {
            if (QuickControlTime.Next(box.Text, DateTime.Now) is { } until) _ = RunTileActionAsync(cancel => time.ApplyAsync(until, cancel));
            else Say($"Type a time, such as {DateTime.Today.AddHours(18.5):t}.");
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
