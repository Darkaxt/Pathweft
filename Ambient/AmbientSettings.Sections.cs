// AMB-65 (docs/AMBILIGHT-PARITY.md): one section of the rows of Settings, Lights, for a card of another page.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientSettings
{
    /// The rows of each section by their keys, in the order they have there.
    static readonly Dictionary<string, string[]> Sections = new()
    {
        ["follow"] = ["fps", "strategy", "depth", "adaptive_min", "adaptive_max", "black_bar_detect", "saturation", "fullscreen", "fullscreen_now", "smoothing_mode", "smoothing", "ema_alpha", "scene_cut"],
        ["blur"] = ["blur"],
        ["rest"] = ["brightness", "min_luminance", "follow_display_brightness", "display_now", "standby", "standby_brightness", "effect_center_x", "effect_center_y", "standby_preview", "ready"],
        ["screen"] = ["managed", "imported", "DayT", "DayB", "NightT", "NightB"],
        ["schedule"] = ["IsManualSunriseSunsetEnabled", "ManualSunriseTime", "ManualSunsetTime", "Latitude", "Longitude", "place_now", "transition", "lead"],
        ["behaviour"] = ["IsConfigurationSmoothingEnabled", "gentle", "IsPauseWhenFullScreenEnabled", "IsDefaultToDayConfigurationEnabled", "IsGammaPollingEnabled", Leaving, "left_add"],
    };

    /// The section's rows in a panel of their own, taken out of where they stood. They stay bound to the draft, and shown as before.
    /// follow, blur, rest, programs; night, screen, schedule, behaviour, shortcuts.
    internal StackPanel Take(string section)
    {
        var to = new StackPanel();
        if (section switch { "programs" => programs, "night" => night, "shortcuts" => shortcuts, _ => null } is { } whole)
        {
            foreach (var row in whole.Children.Cast<UIElement>().Skip(1).ToArray()) { whole.Children.Remove(row); to.Children.Add(row); } // its heading stays
            (whole.Parent as Panel)?.Children.Remove(whole);
            return to;
        }
        Panel[] stacks = [output, screen, screenOptions];
        foreach (string key in Sections[section])
        {
            var row = controls.GetValueOrDefault(key);
            while (row?.Parent is FrameworkElement up && !stacks.Contains(up)) row = up;
            if (row?.Parent is not Panel from) continue; // these rows were not made, or are taken
            from.Children.Remove(row);
            to.Children.Add(row);
        }
        return to;
    }

    /// The light's name, its level in the room that is left, and its switch.
    Grid NightRow(string light, Slider slider, FrameworkElement value, CheckBox follow)
    {
        var name = new TextBlock { Text = light, ToolTip = light, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var row = new Grid { Margin = new(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto, SharedSizeGroup = "NightName" });
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        FrameworkElement[] cells = [name, slider, value, follow];
        for (int i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); row.Children.Add(cells[i]); }
        LayNight(row);
        return row;
    }

    /// Where the room is too small for one row, as in the smallest Settings window, the name stands above the rest.
    void LayNight(Grid row)
    {
        const double OneRow = 500;
        double room = nightRows.ActualWidth;
        bool narrow = room is > 0 and < OneRow;
        var name = (TextBlock)row.Children[0];
        Grid.SetColumnSpan(name, narrow ? 4 : 1);
        name.MaxWidth = narrow || room == 0 ? double.PositiveInfinity : room * 0.3;
        ((Slider)row.Children[1]).Margin = new(narrow ? 0 : 12, 0, 0, 0);
        for (int i = 1; i < row.Children.Count; i++) Grid.SetRow(row.Children[i], narrow ? 1 : 0);
    }

    // ---- how wide the controls are: in Settings always the same, in a card what the words leave

    static readonly DependencyProperty SliderWidthProperty = DependencyProperty.RegisterAttached("SliderWidth", typeof(double), typeof(AmbientSettings), new FrameworkPropertyMetadata(180.0, FrameworkPropertyMetadataOptions.Inherits));
    static readonly DependencyProperty ListWidthProperty = DependencyProperty.RegisterAttached("ListWidth", typeof(double), typeof(AmbientSettings), new FrameworkPropertyMetadata(242.0, FrameworkPropertyMetadataOptions.Inherits));

    static void Sized(FrameworkElement control, DependencyProperty by) => control.SetBinding(WidthProperty, new Binding { Path = new PropertyPath(by), RelativeSource = RelativeSource.Self });

    /// The controls of rows that were taken end together at the right edge and leave the words their room.
    internal static void Fit(StackPanel rows)
    {
        const double Value = 98, Words = 160; // the value with its arrows, and most of the labels
        rows.SizeChanged += (_, e) =>
        {
            double slider = Math.Clamp(e.NewSize.Width - Words - Value, 90, 340);
            rows.SetValue(SliderWidthProperty, slider);
            rows.SetValue(ListWidthProperty, slider + Value);
        };
    }
}
