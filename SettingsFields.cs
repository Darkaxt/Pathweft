using System.Windows;
using System.Windows.Controls;

namespace FileExplorer;

internal static class SettingsFields
{
    /// The look of a text field in Pathweft's own colours; without it Windows draws a white one. Narrow: for a few digits.
    internal static TextBox Styled(this TextBox box, bool narrow = false)
    {
        box.SetResourceReference(FrameworkElement.StyleProperty, "AuxiliaryText");
        if (narrow) box.Padding = new Thickness(6, 5, 6, 5);
        return box;
    }
}
