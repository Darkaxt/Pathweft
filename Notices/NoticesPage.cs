// KEY-04 (docs/TOOLKIT.md): Settings, Notices page (in General group). Uses ThermalsChoice-style rows (Star + 160 px)
// and shows the notice options and kinds only while the main switch is on.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer.Notices;

internal sealed class NoticesPage : ContentControl
{
    sealed record Choice<T>(T Value, string Label);

    readonly CheckBox enabledBox = new() { Content = "Show on-screen notices", Margin = new(0, 3, 0, 6) };
    readonly ComboBox positionCombo = new() { DisplayMemberPath = "Label" };
    readonly ComboBox durationCombo = new() { DisplayMemberPath = "Label" };
    readonly ComboBox displayCombo = new() { DisplayMemberPath = "Label" };
    readonly CheckBox fullscreenBox = new() { Content = "Show over full-screen programs", Margin = new(0, 4, 0, 8) };
    readonly StackPanel detailsPanel = new();
    readonly Dictionary<string, CheckBox> kindBoxes = [];
    bool filling;

    static readonly Choice<NoticePosition>[] Positions =
    [
        new(NoticePosition.TopLeft, "Top left"), new(NoticePosition.TopCenter, "Top centre"), new(NoticePosition.TopRight, "Top right"),
        new(NoticePosition.CenterLeft, "Centre left"), new(NoticePosition.Center, "Centre"), new(NoticePosition.CenterRight, "Centre right"),
        new(NoticePosition.BottomLeft, "Bottom left"), new(NoticePosition.BottomCenter, "Bottom centre"), new(NoticePosition.BottomRight, "Bottom right"),
    ];

    static readonly Choice<NoticeDisplay>[] Displays =
    [
        new(NoticeDisplay.Primary, "Main display"),
        new(NoticeDisplay.Pointer, "Display with pointer"),
        new(NoticeDisplay.All, "All displays"),
    ];

    internal NoticesPage()
    {
        Focusable = false;
        AutomationProperties.SetName(this, "Notices");
        positionCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        durationCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        displayCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(enabledBox, "Show on-screen notices");
        AutomationProperties.SetName(positionCombo, "Notice position");
        AutomationProperties.SetName(durationCombo, "Notice duration");
        AutomationProperties.SetName(displayCombo, "Notice display");
        AutomationProperties.SetName(fullscreenBox, "Show over full-screen programs");

        foreach (var p in Positions) positionCombo.Items.Add(p);
        for (int s = 1; s <= 10; s++) durationCombo.Items.Add(new Choice<int>(s, s == 1 ? "1 second" : $"{s} seconds"));
        foreach (var d in Displays) displayCombo.Items.Add(d);

        enabledBox.Click += (_, _) =>
        {
            detailsPanel.Visibility = enabledBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            Save();
            if (enabledBox.IsChecked == true && !Agent.IsReady)
                _ = Agent.ApplyAsync(Environment.ProcessPath);
        };
        positionCombo.SelectionChanged += (_, _) => Save();
        durationCombo.SelectionChanged += (_, _) => Save();
        displayCombo.SelectionChanged += (_, _) => Save();
        fullscreenBox.Click += (_, _) => Save();

        detailsPanel.Children.Add(ChoiceRow("Position", positionCombo));
        detailsPanel.Children.Add(ChoiceRow("Time on screen", durationCombo));
        detailsPanel.Children.Add(ChoiceRow("Display", displayCombo));
        detailsPanel.Children.Add(fullscreenBox);

        detailsPanel.Children.Add(new TextBlock { Text = "Notice kinds", FontWeight = FontWeights.SemiBold, Margin = new(0, 6, 0, 4) });
        foreach (var (id, label) in NoticeSettings.AllKinds)
        {
            var box = new CheckBox { Content = label, Margin = new(0, 2, 0, 2) };
            AutomationProperties.SetName(box, label);
            box.Click += (_, _) => Save();
            kindBoxes[id] = box;
            detailsPanel.Children.Add(box);
        }

        var root = new StackPanel();
        root.Children.Add(enabledBox);
        root.Children.Add(detailsPanel);
        Content = root;
        Load();
    }

    static Grid ChoiceRow(string label, FrameworkElement control)
    {
        var row = new Grid { Margin = new(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(160) });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) });
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    void Load()
    {
        filling = true;
        var data = NoticeSettings.Read();
        enabledBox.IsChecked = data.On;
        detailsPanel.Visibility = data.On ? Visibility.Visible : Visibility.Collapsed;
        positionCombo.SelectedItem = Positions.FirstOrDefault(p => p.Value == data.Position) ?? Positions[7];
        durationCombo.SelectedIndex = Math.Clamp(data.DurationSeconds, 1, 10) - 1;
        displayCombo.SelectedItem = Displays.FirstOrDefault(d => d.Value == data.Display) ?? Displays[0];
        fullscreenBox.IsChecked = data.ShowOverFullscreen;
        foreach (var (id, box) in kindBoxes)
            box.IsChecked = data.IsKindEnabled(id);
        filling = false;
    }

    void Save()
    {
        if (filling) return;
        var kinds = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var (id, box) in kindBoxes)
            kinds[id] = box.IsChecked == true;
        var pos = positionCombo.SelectedItem is Choice<NoticePosition> p ? p.Value : NoticePosition.BottomCenter;
        int dur = durationCombo.SelectedItem is Choice<int> s ? s.Value : 2;
        var disp = displayCombo.SelectedItem is Choice<NoticeDisplay> d ? d.Value : NoticeDisplay.Primary;
        NoticeSettings.Write(new NoticeData(enabledBox.IsChecked == true, pos, dur, disp, fullscreenBox.IsChecked == true, kinds));
    }
}
