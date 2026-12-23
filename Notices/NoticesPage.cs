// KEY-04 (docs/TOOLKIT.md): Settings, Notices page.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer.Notices;

internal sealed class NoticesPage : ContentControl
{
    sealed record Choice<T>(T Value, string Label);

    readonly CheckBox enabledBox = new() { Content = "Show on-screen notices", Margin = new(0, 3, 0, 6) };
    readonly ComboBox positionCombo = new() { DisplayMemberPath = "Label", Width = 160 };
    readonly ComboBox durationCombo = new() { DisplayMemberPath = "Label", Width = 120 };
    readonly ComboBox displayCombo = new() { DisplayMemberPath = "Label", Width = 180 };
    readonly CheckBox fullscreenBox = new() { Content = "Show over full-screen programs", Margin = new(0, 4, 0, 8) };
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

        enabledBox.Click += (_, _) => Save();
        positionCombo.SelectionChanged += (_, _) => Save();
        durationCombo.SelectionChanged += (_, _) => Save();
        displayCombo.SelectionChanged += (_, _) => Save();
        fullscreenBox.Click += (_, _) => Save();

        var root = new StackPanel();
        root.Children.Add(enabledBox);
        root.Children.Add(Row("Position", positionCombo));
        root.Children.Add(Row("Time on screen", durationCombo));
        root.Children.Add(Row("Display", displayCombo));
        root.Children.Add(fullscreenBox);

        root.Children.Add(new TextBlock { Text = "Notice kinds", FontWeight = FontWeights.SemiBold, Margin = new(0, 6, 0, 4) });
        foreach (var (id, label) in NoticeSettings.AllKinds)
        {
            var box = new CheckBox { Content = label, Margin = new(0, 2, 0, 2) };
            AutomationProperties.SetName(box, label);
            box.Click += (_, _) => Save();
            kindBoxes[id] = box;
            root.Children.Add(box);
        }

        Content = root;
        Load();
    }

    static Grid Row(string label, FrameworkElement control)
    {
        var row = new Grid { Margin = new(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) });
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    void Load()
    {
        filling = true;
        var data = NoticeSettings.Read();
        enabledBox.IsChecked = data.On;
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
