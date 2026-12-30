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
        var name = Words(level.Label); name.ToolTip = level.Label;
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

        FrameworkElement badge = null;
        if (AmbientKindIcons.Picture(level.KindKey) is { } picture)
        {
            var img = new Image { Source = picture, Width = 32, Height = 32, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = level.Sign?.Kind ?? level.Label };
            System.Windows.Media.RenderOptions.SetBitmapScalingMode(img, System.Windows.Media.BitmapScalingMode.HighQuality);
            AutomationProperties.SetName(img, level.Sign?.Kind ?? level.Label);
            badge = img;
        }
        else if (level.Sign is { } sign)
        {
            var glyph = Icon(sign.Glyph, 16); glyph.Width = 32; glyph.Margin = new Thickness(0, 0, 6, 0); glyph.ToolTip = sign.Kind;
            AutomationProperties.SetName(glyph, sign.Kind);
            badge = glyph;
        }

        // Put the name on its own line above the slider when it would not fit beside the slider.
        bool stacked = level.Label.Length > 10;
        if (stacked)
        {
            var grid = new Grid { Margin = new Thickness(0, 2, 10, 4) };
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            if (badge != null) grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            int col = 0;
            Grid.SetRowSpan(mute, 2); Grid.SetColumn(mute, col++); grid.Children.Add(mute);
            if (badge != null) { Grid.SetRowSpan(badge, 2); Grid.SetColumn(badge, col++); grid.Children.Add(badge); }
            name.Margin = new Thickness(2, 0, 0, 1);
            (name.TextTrimming, name.TextWrapping) = (TextTrimming.None, TextWrapping.Wrap);
            Grid.SetColumn(name, col); Grid.SetColumnSpan(name, 2); grid.Children.Add(name);
            Grid.SetRow(slider, 1); Grid.SetColumn(slider, col); grid.Children.Add(slider);
            Grid.SetRow(value, 1); Grid.SetColumn(value, col + 1); grid.Children.Add(value);
            return grid;
        }

        var row = new DockPanel { Margin = new Thickness(0, 2, 10, 2), Children = { mute } };
        DockPanel.SetDock(mute, Dock.Left);
        if (badge != null) { DockPanel.SetDock(badge, Dock.Left); row.Children.Add(badge); }
        name.Margin = new Thickness(2, 0, 8, 0);
        DockPanel.SetDock(name, Dock.Left); DockPanel.SetDock(value, Dock.Right);
        foreach (var part in new UIElement[] { name, value, slider }) row.Children.Add(part);
        return row;
    }

    bool folded = ThermalsSettings.Read().LightsFolded; // AMB-54: only the level of all lights
    bool direct; // it opened with the levels: Esc closes it, and Back leads to the tiles
    AmbientWhen when; // the day and time in the open choices

    void AddLevels(Panel list, QuickControlLevel[] levels)
    {
        foreach (var level in folded && levels.Length > 2 ? levels[..1] : levels) list.Children.Add(LevelRow(level));
        if (levels.Length <= 2) return; // one light has nothing to fold
        var fold = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Words(folded ? "Show each light" : "Only all lights"), Icon(folded ? "\uE70D" : "\uE70E", 10) } }, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 2, 0, 6) };
        ((FrameworkElement)((StackPanel)fold.Content).Children[1]).Margin = new Thickness(8, 0, 0, 0);
        fold.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(fold, folded ? "Show the level of each light" : "Show only the level of all lights");
        fold.Click += (_, _) =>
        {
            folded = !folded;
            Render();
            try { AmbientPlace.Keep(ThermalsSettings.LightsFoldedKey, folded); }
            catch (InvalidOperationException error) { Say(error.Message); }
        };
        list.Children.Add(fold);
    }

    /// AMB-54: the levels of the lights first, when that was chosen. Without lights it opens as usual.
    void OpenWithLevels()
    {
        direct = ThermalsSettings.Read().LightsLevels && controller.Current?.Ambient != null;
        if (direct) activeChevronTileId = "ambient.lights";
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
    static string Shape(QuickControlTile tile) => string.Join("|", (tile.Levels ?? []).Select(l => l.Id + l.Label + l.Value).Concat((tile.Choices ?? []).Select(c => c.Id + c.Label + c.Selected + c.Fixed)).Append(tile.Says));

    /// Nobody is dragging, typing or waiting for a change in them.
    bool ChoicesAtRest => levelsWaiting.Count == 0 && levelsSending.IsCompleted && !busy && when?.Choosing != true && !bodyHost.IsKeyboardFocusWithin && Mouse.LeftButton == MouseButtonState.Released;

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
        var field = when = new AmbientWhen(time.Start);
        var set = new Button { Content = "Set", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        set.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(set, time.Label + ": set");
        void Apply()
        {
            if (field.Read(out string why) is { } until) _ = RunTileActionAsync(cancel => time.ApplyAsync(until, cancel));
            else Say(why);
        }
        set.Click += (_, _) => Apply();
        field.Entered += Apply;
        return new StackPanel
        {
            Margin = new Thickness(6, 6, 10, 3),
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { mark, name } }, new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(22, 4, 0, 0), Children = { field, set } } },
        };
    }

    void Say(string text)
    {
        statusText.Text = said = text;
        statusText.Visibility = Visibility.Visible;
    }
}
