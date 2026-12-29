#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FileExplorer;

public partial class PaneView
{
    internal Point? PointerForVerification; // a hidden window has no pointer over its list
    internal double NameWidthForVerification => NameColumn.ActualWidth;
}

public partial class MainWindow
{
    // #746: a plain click on one of several selected files leaves only that one, whichever of them it is; until the
    // button goes up all stay selected, so that they can be dragged together.
    async Task VerifyPlainClick746(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "plain-click")).FullName;
        foreach (var name in new[] { "a.txt", "b.txt", "c.txt", "d.txt" }) File.WriteAllText(Path.Combine(folder, name), name);
        async Task Settle() => await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        // The left-button events do not travel from the row to the list; WPF raises them from these two.
        static void Button(UIElement on, RoutedEvent which) => on.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = which });
        SetSinglePane(false);
        foreach (var pane in new[] { Left, Right })
        {
            await S1Verification.Navigate(pane, folder);
            SetActive(pane);
            var was = pane.Mode;
            try
            {
                foreach (var mode in Enum.GetValues<PaneView.ViewMode>())
                {
                    pane.SetView(mode);
                    await Settle();
                    foreach (bool otherColumn in mode == PaneView.ViewMode.Details ? new[] { false, true } : new[] { false })
                        foreach (string clicked in new[] { "a.txt", "c.txt" })
                        {
                            pane.SetSelection(e => e.Name != "d.txt");
                            var row = pane.Items.Single(e => e.Name == clicked);
                            var shown = pane.List.ItemContainerGenerator.ContainerFromItem(row) as ListViewItem;
                            int before = active.Selected.Count, held = 0;
                            if (shown != null)
                            {
                                pane.PointerForVerification = shown.TranslatePoint(new Point(otherColumn ? pane.NameWidthForVerification + 10 : 10, shown.ActualHeight / 2), pane.List);
                                Button(shown, Mouse.PreviewMouseDownEvent);
                                held = active.Selected.Count;
                                Button(shown, Mouse.PreviewMouseUpEvent);
                            }
                            var left = active.Selected.Select(e => e.Name).ToArray();
                            check(before == 3 && held == 3 && left.SequenceEqual(new[] { clicked }) && ReferenceEquals(pane.List.AnchorForVerification, row),
                                $"#746: a plain click on {clicked}, one of three selected files, leaves only it for the commands and the next Shift+click ({pane.Name}, {mode}{(otherColumn ? ", outside the Name column" : "")}; {before} selected, {held} while pressed, then {string.Join(", ", left)})");
                        }
                }
            }
            finally { pane.PointerForVerification = null; pane.SetView(was); }
        }
        // Type-to-find had the same line: a letter that finds the first of several selected files selects only that one.
        await S1Verification.Navigate(Left, folder);
        SetActive(Left);
        Left.SetSelection(e => e.Name != "d.txt");
        Left.List.Find("a", unchecked(Environment.TickCount + 60000));
        check(active.Selected.Select(e => e.Name).SequenceEqual(new[] { "a.txt" }), "#746: typing the first letter of the first selected file leaves only that file selected");
        SetSinglePane(true);
        SetActive(Left);
    }
}
#endif
