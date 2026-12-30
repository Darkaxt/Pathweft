// AMB-65 (docs/AMBILIGHT-PARITY.md): the first tab of the Lights page: the picture of the screen with the lights' colours, the levels, how the
// lights are doing with the switches, and the values of the output, which are the same rows and the same draft as in Settings.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientPage
{
    readonly AmbientMapCanvas screenPicture = new(AmbientDrafts.Shared.Map, look: true);
    readonly TextBlock screenSays = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    readonly AmbientSettings values = new(AmbientParts.Output, apart: true);
    readonly Button animations = new() { Content = "Animations", MinHeight = 28, Padding = new(10, 3, 10, 3), Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Button toPrograms = new() { Content = "Levels by program", MinHeight = 28, Padding = new(10, 3, 10, 3), Margin = new(8, 0, -8, 0), VerticalAlignment = VerticalAlignment.Center };
    AmbientFeed screenFeed;
    Border screenCard;
    AmbientColumns body;

#if DEBUG
    internal AmbientMapCanvas PictureForVerification => screenPicture;
    internal AmbientFeed FeedForVerification => screenFeed;
    internal AmbientSettings ValuesForVerification => values;
    internal string PictureSaysForVerification => screenSays.Visibility == Visibility.Visible ? screenSays.Text : null;
    internal AmbientColumns FrontForVerification => body;
    internal TextBlock GoneForVerification => gone;
    internal Button ToProgramsForVerification => toPrograms;
#endif

    ScrollViewer BuildFront(Border levels, Border state)
    {
        screenSays.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        gone.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        gone.Margin = new(36, 4, 0, 0);
        var title = new TextBlock { Text = "Screen" };
        title.SetResourceReference(StyleProperty, "AuxiliaryHeading");
        (title.Margin, title.VerticalAlignment) = (new(0, 0, 12, 0), VerticalAlignment.Center);
        animations.SetResourceReference(StyleProperty, "AuxiliaryAction");
        animations.ToolTip = "Moving pictures and sound effects to try the lights with, in the browser";
        AutomationProperties.SetName(animations, (string)animations.ToolTip);
        animations.Click += (_, _) => { refused = AmbientMapTab.ShowAnimations(); ShowState(); };
        var blur = values.Take("blur");
        AmbientSettings.Fit(blur);
        (blur.Width, blur.VerticalAlignment) = (320, VerticalAlignment.Center);
        var heading = new DockPanel { MinHeight = 32, Margin = new(0, -4, 0, 8) };
        foreach (var part in new FrameworkElement[] { animations, blur }) { DockPanel.SetDock(part, Dock.Right); heading.Children.Add(part); }
        heading.Children.Add(title);
        DockPanel.SetDock(heading, Dock.Top); DockPanel.SetDock(screenSays, Dock.Bottom);
        screenCard = new Border { Child = new DockPanel { Children = { heading, screenSays, screenPicture } } };
        screenCard.SetResourceReference(StyleProperty, "AuxiliaryCard");
        AutomationProperties.SetName(screenCard, "Screen");
        screenPicture.Clicked += light => ShowOnMap(light, null);
        screenFeed = new(client, screenPicture, screenPicture);
        screenFeed.Read += () =>
        {
            // that nobody answers is said for the whole page
            screenSays.Text = screenFeed.Trouble ?? "";
            screenSays.Visibility = screenSays.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        };

        StackPanel Rows(string section)
        {
            var rows = values.Take(section);
            AmbientSettings.Fit(rows);
            return rows;
        }
        Border programs = Card("Levels in fullscreen programs", Rows("programs")), rest = Card("Brightness and standby", Rows("rest"));
        toPrograms.SetResourceReference(StyleProperty, "AuxiliaryAction");
        toPrograms.ToolTip = "Levels of their own for fullscreen programs";
        AutomationProperties.SetName(toPrograms, (string)toPrograms.ToolTip);
        toPrograms.Click += (_, _) => { programs.BringIntoView(); programs.MoveFocus(new(FocusNavigationDirection.First)); };
        var follows = HeadingOf("Colours and changes");
        (follows.Margin, follows.VerticalAlignment) = (new(0), VerticalAlignment.Center);
        DockPanel.SetDock(toPrograms, Dock.Right);
        var follow = Card(new StackPanel { Children = { new DockPanel { Margin = new(0, -4, 0, 2), Children = { toPrograms, follows } }, Rows("follow") } });
        body = new([screenCard, state, levels, follow, rest, programs], levels, [state, follow, rest]) { HorizontalAlignment = HorizontalAlignment.Left };
        screenPicture.Reshaped += () => body.Aspect = AmbientDrafts.Shared.Map.Aspect;
        levels.SizeChanged += (_, _) => FitLevels();
        var scroll = new ScrollViewer { Content = new StackPanel { Children = { values, body, message, start } }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        scroll.SizeChanged += (_, e) =>
        {
            body.Width = Math.Max(0, e.NewSize.Width - 14);
            body.View = e.NewSize.Height;
        };
        return scroll;
    }

    const double Between = 16; // two lights side by side

    /// Two levels side by side where the card is wide enough.
    void FitLevels()
    {
        gone.Visibility = away.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        int most = lights.ActualWidth >= 480 ? 2 : 1;
        foreach (var list in new[] { lights, away }) (list.Columns, list.Margin) = (Math.Clamp(list.Children.Count, 1, most), new(0, 0, -Between, 0));
    }

    /// What a light's row has that the one for all lights has not: its switch, its number of LEDs and the way to the light map.
    void Following(LevelRow row, string id, DockPanel to)
    {
        row.Follows = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 0, 2), Visibility = Visibility.Collapsed };
        row.Follows.Click += (_, _) => drafts.Map.Enable(id, null, row.Follows.IsChecked == true);
        row.Leds = Words("", 11);
        row.Leds.Margin = new(8, 0, 4, 2);
        row.Leds.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        row.Map = IconButton("\uE707", "", "Show on the map");
        (row.Map.Width, row.Map.Height) = (28, 24);
        row.Map.Click += (_, _) => ShowOnMap(id, null);
        DockPanel.SetDock(row.Map, Dock.Right); DockPanel.SetDock(row.Leds, Dock.Right);
        to.Children.Add(row.Map); to.Children.Add(row.Leds); to.Children.Add(row.Follows);
    }

    /// Among the lights that are connected, or among the others, which have no level to set.
    void Place(LevelRow row, bool there)
    {
        var to = there ? lights : away;
        if (row.Root.Parent != to)
        {
            (row.Root.Parent as Panel)?.Children.Remove(row.Root);
            to.Children.Add(row.Root);
        }
        row.Root.Margin = new(-6, 4, Between, 4);
        foreach (var part in new UIElement[] { row.Mute, row.Slider, row.Value }) part.Visibility = there ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan((UIElement)row.Name.Parent, 2);
        foreach (var words in new[] { row.Name, row.Sign }) words.SetResourceReference(TextBlock.ForegroundProperty, there ? "Palette.E8EEF6" : "Muted");
    }

    /// The switches as the draft has them.
    void ShowFollowing()
    {
        if (State is not { } now) return;
        foreach (var light in now.Levels.Lights)
        {
            if (!rows.TryGetValue(light.Id, out var row)) continue;
            var on = drafts.IsOf(now.At) ? drafts.Map.Enabled(light.Id, null) : now.Follows(light.Id);
            row.Follows.Visibility = row.Map.Visibility = on == null ? Visibility.Collapsed : Visibility.Visible;
            row.Follows.IsChecked = on == true;
            row.Follows.ToolTip = on == true ? "Follows the screen" : "Left alone";
            int leds = now.Device(light.Id) is { Leds: > 0 } device ? device.Leds : now.Leds(light.Id);
            string count = leds == 0 ? "" : leds == 1 ? "1 LED" : $"{leds} LEDs";
            row.Leds.Text = count;
            AutomationProperties.SetHelpText(row.Follows, light.Online ? "" : "Not connected");
        }
    }
}
