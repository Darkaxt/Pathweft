using System.Windows;

namespace FileExplorer;

/// PROG-26, Contract 10 (docs/DOWNLOADS-PARITY.md): each control of the Downloads page, its Add box, its Details and its settings names, where it is
/// bound, what does the same in a request of another program: "change.queue=top" is the member queue of change with the value top. A choice box names
/// the member; its entries are the values. "window:" and "owner:" are what no program does. A check compares both sides.
internal static class DownloadFunctions
{
    static readonly DependencyProperty DoesProperty = DependencyProperty.RegisterAttached("Does", typeof(string), typeof(DownloadFunctions));

    /// Several are separated by spaces.
    internal static T Does<T>(this T control, string functions) where T : DependencyObject
    {
        control.SetValue(DoesProperty, functions);
        return control;
    }

    internal static T Sets<T>(this T control, params string[] settings) where T : DependencyObject => control.Does(string.Join(' ', settings.Select(s => "settings.set." + s)));

    internal static string[] Of(DependencyObject control) => (control.GetValue(DoesProperty) as string)?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
}
