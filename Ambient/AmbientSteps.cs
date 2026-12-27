// AMB-55 (docs/AMBILIGHT-PARITY.md): a value beside a slider: arrows that repeat while they are held, Up, Down and the wheel in the
// field and on the slider that has the focus. After OfficeInputs.h of https://github.com/Darkaxt/OpenRGB-Ambient at 2fb7f47.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;

namespace FileExplorer.Ambient;

internal static class AmbientSteps
{
    static ControlTemplate template;
    static ControlTemplate Template => template ??= (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate TargetType="RepeatButton" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Border x:Name="Bd" Background="Transparent" CornerRadius="3">
            <TextBlock Text="{TemplateBinding Content}" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="7" HorizontalAlignment="Center" VerticalAlignment="Center" Foreground="{DynamicResource Palette.B4BFCE}"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="Background" Value="{DynamicResource Palette.14FFFFFF}"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    static RepeatButton Arrow(string glyph, string name, Action run)
    {
        var button = new RepeatButton { Content = glyph, Template = Template, Width = 18, Height = 13, Focusable = false, IsTabStop = false, Delay = 400, Interval = 60 };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => run();
        return button;
    }

    /// The field with its arrows. step: 1 or -1, after what was typed has been taken.
    internal static StackPanel Beside(TextBox value, string name, Action<int> step)
    {
        value.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Up or Key.Down)) return;
            step(e.Key == Key.Up ? 1 : -1);
            e.Handled = true;
        };
        value.PreviewMouseWheel += (_, e) =>
        {
            if (!value.IsKeyboardFocusWithin) return; // the page scrolls
            step(Math.Sign(e.Delta));
            e.Handled = true;
        };
        var arrows = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(2, 0, 0, 0), Children = { Arrow("\uE70E", name + ": more", () => step(1)), Arrow("\uE70D", name + ": less", () => step(-1)) } };
        arrows.SetBinding(UIElement.IsEnabledProperty, new System.Windows.Data.Binding(nameof(UIElement.IsEnabled)) { Source = value });
        return new() { Orientation = Orientation.Horizontal, Children = { value, arrows } };
    }

    /// taken: takes what was typed and not entered yet.
    internal static StackPanel Beside(TextBox value, string name, Slider slider, Action taken)
    {
        void Step(int by) { taken(); slider.Value = Math.Clamp(Math.Round(slider.Value + by * slider.SmallChange, 3), slider.Minimum, slider.Maximum); }
        slider.PreviewMouseWheel += (_, e) =>
        {
            if (!slider.IsKeyboardFocusWithin) return;
            Step(Math.Sign(e.Delta));
            e.Handled = true;
        };
        return Beside(value, name, Step);
    }

#if DEBUG
    internal static RepeatButton[] ArrowsForVerification(TextBox value) => value.Parent is Panel { Children: [_, Panel arrows] } ? [.. arrows.Children.OfType<RepeatButton>()] : [];
#endif
}
