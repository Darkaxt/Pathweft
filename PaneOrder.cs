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
    long orderedAt;

    /// Values the shown order may depend on changed. The rows are looked at once shortly after, however many arrive, and at most once a second.
    void OrderSoon()
    {
        if (sortKey is "Name" or "Type" || indexedSearch || SpaceAnalyzing || orderTimer?.IsEnabled == true) return;
        if (orderTimer == null)
        {
            orderTimer = new(DispatcherPriority.Background, Dispatcher);
            orderTimer.Tick += (_, _) => { orderTimer.Stop(); KeepOrder(); };
        }
        orderTimer.Interval = Environment.TickCount64 - orderedAt >= NextOrder.TotalMilliseconds ? FirstOrder : NextOrder;
        orderTimer.Start();
    }

    void KeepOrder()
    {
        if (view?.CustomSort is not { } order || indexedSearch || SpaceAnalyzing || InOrder(order)) return;
        // Rows never move under a pressed button (a drag, a click, a rubber band) or a name being typed.
        if (Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed || items.Any(e => e.Renaming)) { OrderSoon(); return; }
        orderedAt = Environment.TickCount64;
        bool keyboard = List.IsKeyboardFocusWithin, was = bulkSelect;
        bulkSelect = true; // the selection stays; the footer need not count it again
        try { view.Refresh(); }
        finally { bulkSelect = was; }
        // The keyboard stays with the selected row while it is on screen, else with the list; nothing is scrolled.
        if (keyboard)
            Dispatcher.BeginInvoke(() =>
            {
                if (List.IsKeyboardFocusWithin && Keyboard.FocusedElement != List) return;
                if (List.SelectedItem is { } row && List.ItemContainerGenerator.ContainerFromItem(row) is UIElement shown) shown.Focus(); else List.Focus();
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
    internal string[] OrderForVerification => view.Cast<Entry>().Where(e => !e.IsUp).Select(e => e.Name).ToArray();
#endif
}
