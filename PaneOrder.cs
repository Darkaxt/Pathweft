using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace FileExplorer;

// CORE-48 (owner, 2026-12-22, with a folder sorted by Size whose folders were in name order: "it says that it is sorting by Size but
// you can tell it is not"): folder sizes, their latest change, contents, versions and other read values arrive after the rows are
// sorted, and a file can change while it is listed. The list is put in order again when they do.
public partial class PaneView
{
    static readonly TimeSpan FirstOrder = TimeSpan.FromMilliseconds(300), NextOrder = TimeSpan.FromSeconds(1);
    DispatcherTimer orderTimer;
    long lookedAt, draggedOverAt;

    /// Values the shown order may depend on changed. The rows are looked at once shortly after, however many arrive, and at most once a second.
    void OrderSoon()
    {
        if (sortKey is "Name" or "Type" || indexedSearch || SpaceAnalyzing || orderTimer?.IsEnabled == true) return;
        if (orderTimer == null)
        {
            orderTimer = new(DispatcherPriority.Background, Dispatcher);
            orderTimer.Tick += (_, _) => { orderTimer.Stop(); KeepOrder(); };
        }
        orderTimer.Interval = Environment.TickCount64 - lookedAt >= NextOrder.TotalMilliseconds ? FirstOrder : NextOrder;
        orderTimer.Start();
    }

    void KeepOrder()
    {
        lookedAt = Environment.TickCount64;
        if (view?.CustomSort is not { } order || indexedSearch || SpaceAnalyzing || InOrder(order)) return;
        // Rows never move under a pressed button (a drag, a click, a rubber band), files dragged in from another program, or a name
        // being typed.
        if (Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed || lookedAt - draggedOverAt < 1000 || items.Any(e => e.Renaming)) { OrderSoon(); return; }
        // The keyboard is on a row, not on a place: containers are reused, so it is given to the same row's new container.
        object focused = List.IsKeyboardFocusWithin ? (Keyboard.FocusedElement as FrameworkElement)?.DataContext : null;
        bool keyboard = List.IsKeyboardFocusWithin, was = bulkSelect;
        var scroller = FindScroller(List);
        double offset = scroller?.VerticalOffset ?? 0;
        bulkSelect = true; // the selection stays; the footer need not count it again
        try { view.Refresh(); }
        finally { bulkSelect = was; }
        Dispatcher.BeginInvoke(() =>
        {
            if (keyboard && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
            {
                if (focused != null && List.ItemContainerGenerator.ContainerFromItem(focused) is UIElement shown) shown.Focus(); else List.Focus();
            }
            if (scroller != null && scroller.VerticalOffset != offset) scroller.ScrollToVerticalOffset(offset);
        }, DispatcherPriority.Loaded);
    }

    /// Whether the rows shown are in the order the header says; with date groups, each group by itself.
    bool InOrder(System.Collections.IComparer order)
    {
        bool grouped = view.GroupDescriptions.Count > 0;
        Entry before = null;
        foreach (Entry row in view)
        {
            if (before != null && (!grouped || before.DateGroup == row.DateGroup) && order.Compare(before, row) > 0) return false;
            before = row;
        }
        return true;
    }

#if DEBUG
    internal double ScrollOffsetForVerification => FindScroller(List)?.VerticalOffset ?? 0;
    internal string[] OrderForVerification => view.Cast<Entry>().Where(e => !e.IsUp).Select(e => e.Name).ToArray();
#endif
}
