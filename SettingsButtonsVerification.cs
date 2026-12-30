#if DEBUG
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer;

public partial class SettingsWindow
{
    /// #896: the buttons with a text below `root` that do not have the one look of the Settings pages. Glyph buttons inside rows, colours and
    /// the segments of a pill have their own.
    internal static string[] UnlikeButtonsForVerification(DependencyObject root)
    {
        object look = Application.Current.FindResource("Tab"), segment = Application.Current.FindResource("NetworkSegment");
        return [.. TextButtons(root).Where(b => !ReferenceEquals(b.Style, look) && !ReferenceEquals(b.Style, segment)).Select(b => (string)b.Content)];
    }

    static IEnumerable<Button> TextButtons(DependencyObject node)
    {
        if (node is Button { Content: string } button && !button.FontFamily.Source.Contains("Fluent Icons", StringComparison.Ordinal)) yield return button;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var found in TextButtons(child)) yield return found;
    }

    /// Every page that is built here. The Laptop and the Lights page are checked on their fixtures in the "thermals" scenario.
    internal void VerifyButtons896(Action<bool, string> check)
    {
        EnsureLatePagesBuilt();
        var unlike = pageEntries.Select(p => (p.Title, Buttons: UnlikeButtonsForVerification(p.Card))).Where(p => p.Buttons.Length > 0).Select(p => p.Title + ": " + string.Join(", ", p.Buttons)).ToArray();
        string[] all = [.. pageEntries.SelectMany(p => TextButtons(p.Card)).Select(b => (string)b.Content)];
        string[] named = ["Remastered 7", "Kinda 10", "Proper 11", "Copy from StartAllBack", "Archive working copies…", "Open settings folder", "Open the spike log", "Check now"];
        check(unlike.Length == 0 && named.All(all.Contains), $"#896 the {all.Length} text buttons on the Settings pages have one look; not alike: {string.Join(" | ", unlike)}; not found: {string.Join(", ", named.Except(all))}");
    }
}
#endif
