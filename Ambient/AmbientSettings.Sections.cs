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
        ["colours"] = ["strategy", "depth", "adaptive_min", "adaptive_max", "black_bar_detect", "saturation"],
        ["blur"] = ["blur"],
        ["output"] = ["brightness", "min_luminance", "fullscreen", "fullscreen_now", "follow_display_brightness", "display_now"],
        ["changes"] = ["fps", "smoothing_mode", "smoothing", "ema_alpha", "scene_cut", "standby", "standby_brightness", "effect_center_x", "effect_center_y", "standby_preview", "ready"],
        ["screen"] = ["managed", "imported", "DayT", "DayB", "NightT", "NightB"],
        ["schedule"] = ["IsManualSunriseSunsetEnabled", "ManualSunriseTime", "ManualSunsetTime", "Latitude", "Longitude", "place_now", "transition", "lead"],
        ["behaviour"] = ["IsConfigurationSmoothingEnabled", "gentle", "IsPauseWhenFullScreenEnabled", "IsDefaultToDayConfigurationEnabled", "IsGammaPollingEnabled", Leaving, "left_add"],
    };

    /// The section's rows in a panel of their own, taken out of where they stood. They stay bound to the draft, and shown as before.
    /// colours, blur, output, changes, programs; night, screen, schedule, behaviour, shortcuts.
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
