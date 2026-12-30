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
    /// Only of this picture: the light map has its own choice of what is shown.
    readonly CheckBox overPicture = new() { Content = "LEDs", IsChecked = true, ToolTip = "Show the LEDs with their colours over the picture", Margin = new(14, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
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
    internal CheckBox OverPictureForVerification => overPicture;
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
        const double Label = 36;
        var label = ((Grid)blur.Children[0]).Children.OfType<TextBlock>().First();
        (label.Text, label.ToolTip) = ("Blur", label.Text);
        AmbientSettings.Fit(blur, Label);
        blur.VerticalAlignment = VerticalAlignment.Center;
        overPicture.Click += (_, _) => screenPicture.Shown = overPicture.IsChecked == true ? MapShown.All : MapShown.Nothing;
        AutomationProperties.SetName(overPicture, "Show the LEDs over the picture");
        var heading = new DockPanel { MinHeight = 32, Margin = new(0, -4, 0, 8) };
        heading.Children.Add(title);
        heading.Children.Add(new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Children = { blur, overPicture, animations } });
        // the slider takes what the others leave, so that all stand on one line
        heading.SizeChanged += (_, e) => blur.Width = Math.Clamp(Math.Floor(e.NewSize.Width - title.DesiredSize.Width - overPicture.DesiredSize.Width - animations.DesiredSize.Width), Label + 188, 320);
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
        body = new([screenCard, state, levels, follow, rest, programs], levels, [state, follow, rest], () => lights.Unfolded + away.Unfolded) { HorizontalAlignment = HorizontalAlignment.Left };
        screenPicture.Reshaped += () => body.Aspect = AmbientDrafts.Shared.Map.Aspect;
        foreach (var list in new[] { lights, away }) list.Margin = new(0, 0, -Between, 0);
        var scroll = new ScrollViewer { Content = new StackPanel { Children = { values, body, message, start } }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        scroll.SizeChanged += (_, e) =>
        {
            body.Width = Math.Max(0, e.NewSize.Width - 14);
            body.View = e.NewSize.Height;
        };
        scroll.ScrollChanged += (_, _) => screenFeed.Look();
        return scroll;
    }

    const double Between = 16; // two lights side by side

    /// What a light's row has that the one for all lights has not: its switch, its number of LEDs, its groups and the way to the light map.
    void Following(LevelRow row, string id, DockPanel to)
    {
        row.Follows = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 0, 2), Visibility = Visibility.Collapsed };
        row.Follows.Click += (_, _) => drafts.Map.Enable(id, null, row.Follows.IsChecked == true);
        row.Leds = Words("", 11);
        row.Leds.Margin = new(6, 0, 0, 0);
        row.Leds.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        row.Parts = Words("", 11);
        row.Parts.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        row.Unfold = new() { Content = row.Parts, Padding = new(4, 0, 4, 0), Margin = new(1, -1, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        row.Unfold.SetResourceReference(StyleProperty, "Ghost");
        row.Unfold.Click += (_, _) => { row.Open = !row.Open; ShowFollowing(); };
        row.Map = ToMap(id, null);
        DockPanel.SetDock(row.Map, Dock.Right);
        foreach (var part in new UIElement[] { row.Map, row.Follows }) to.Children.Add(part);
        row.Groups = new() { Margin = new(6, 0, 0, 4), Visibility = Visibility.Collapsed };
        Grid.SetRow(row.Groups, 2); Grid.SetColumn(row.Groups, 1); Grid.SetColumnSpan(row.Groups, 2);
        row.Root.Children.Add(row.Groups);
    }

    /// group null: the whole light.
    Button ToMap(string light, string group)
    {
        var button = IconButton("\uE707", "", "Show on the map");
        (button.Width, button.Height) = (28, 24);
        button.Click += (_, _) => ShowOnMap(light, group);
        return button;
    }

    static string Leds(int count) => count == 0 ? "" : count == 1 ? "1 LED" : $"{count} LEDs";

    /// The light's groups under its row while it is unfolded, each with its switch, which is the light map's, and the way to its place there.
    void ShowGroups(LevelRow row, AmbientLight light, MapGroup[] groups)
    {
        bool many = groups.Length > 1;
        row.Open &= many;
        (row.Leds.Visibility, row.Unfold.Visibility) = many ? (Visibility.Collapsed, Visibility.Visible) : (Visibility.Visible, Visibility.Collapsed);
        row.Groups.Visibility = row.Open ? Visibility.Visible : Visibility.Collapsed;
        if (!many) return;
        row.Parts.Text = $"{row.Leds.Text}, {groups.Length} groups {(row.Open ? "\u25B4" : "\u25BE")}";
        row.Unfold.ToolTip = row.Open ? "Fold the groups" : "Show the groups";
        AutomationProperties.SetName(row.Unfold, $"{light.Name}: {row.Leds.Text}, {groups.Length} groups");
        AutomationProperties.SetItemStatus(row.Unfold, row.Open ? "Unfolded" : "Folded");
        if (!row.Open) return;
        bool away = State.Away(light);
        string shows = $"{light.Name}\t{away}\n" + string.Join("\n", groups.Select(g => $"{g.Id}\t{g.Name}\t{g.Count}"));
        if ((string)row.Groups.Tag != shows)
        {
            row.Groups.Tag = shows;
            row.Groups.Children.Clear();
            foreach (var group in groups)
            {
                var (map, leds, name) = (ToMap(light.Id, group.Id), Words(Leds(group.Count), 11), AmbientSettings.Wrapped(Words(group.Name, 12)));
                AutomationProperties.SetName(map, $"{light.Name}, {group.Name}: show on the light map");
                leds.Margin = new(8, 0, 4, 0);
                leds.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                if (away) name.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                name.ToolTip = group.Name;
                var follows = new CheckBox { Content = name, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(follows, $"{light.Name}, {group.Name}: follows the screen");
                follows.Click += (_, _) => drafts.Map.Enable(light.Id, group.Id, follows.IsChecked == true);
                DockPanel.SetDock(map, Dock.Right); DockPanel.SetDock(leds, Dock.Right);
                row.Groups.Children.Add(new DockPanel { Margin = new(0, 1, 0, 1), Children = { map, leds, follows } });
            }
        }
        for (int i = 0; i < groups.Length; i++) ((CheckBox)((DockPanel)row.Groups.Children[i]).Children[2]).IsChecked = groups[i].Enabled;
    }

    /// Among the lights that are connected, or among the others, which have no level to set. at: which of them it is, in the order of the light map.
    void Place(LevelRow row, bool there, int at)
    {
        var to = there ? lights : away;
        if (to.Children.IndexOf(row.Root) != at)
        {
            (row.Root.Parent as Panel)?.Children.Remove(row.Root);
            to.Children.Insert(at, row.Root);
        }
        row.Root.Margin = new(-6, 3, Between, 3);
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
            row.Leds.Text = Leds(leds);
            ShowGroups(row, light, drafts.IsOf(now.At) ? drafts.Map.Lights.FirstOrDefault(l => l.Id == light.Id)?.Groups ?? [] : []);
            AutomationProperties.SetHelpText(row.Follows, now.Away(light) ? "Not connected" : "");
        }
    }
}
