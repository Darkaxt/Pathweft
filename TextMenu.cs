using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace FileExplorer;

/// BROWSE-18: every text field's right-click menu is Pathweft's own (WPF makes its Cut, Copy, Paste menu of a private type that
/// no style reaches), and a field that ends when the focus leaves it does not end because its own menu took the focus.
internal static class TextMenu
{
    internal static void Register()
    {
        foreach (var type in new[] { typeof(TextBoxBase), typeof(PasswordBox) })
        {
            EventManager.RegisterClassHandler(type, UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((s, _) => Give(s)), true);
            EventManager.RegisterClassHandler(type, UIElement.PreviewMouseRightButtonDownEvent, new MouseButtonEventHandler((s, _) => Give(s)), true);
        }
    }

    static void Give(object sender)
    {
        if (sender is not Control { ContextMenu: null } box) return;
        var menu = new ContextMenu();
        void Add(string header, RoutedUICommand command, string keys) =>
            menu.Items.Add(new MenuItem { Header = header, Command = command, CommandTarget = box, InputGestureText = keys });
        Add("Cut", ApplicationCommands.Cut, "Ctrl+X");
        Add("Copy", ApplicationCommands.Copy, "Ctrl+C");
        Add("Paste", ApplicationCommands.Paste, "Ctrl+V");
        menu.Items.Add(new Separator());
        Add("Select all", ApplicationCommands.SelectAll, "Ctrl+A");
        box.ContextMenu = menu;
    }

    /// True when the focus went to the field's own menu; `left` then runs once the menu has closed, unless the field has the focus back.
    internal static bool Took(object sender, KeyboardFocusChangedEventArgs e, Action left)
    {
        if (sender is not Control { ContextMenu: { } menu } box) return false;
        if (!menu.IsOpen && !(e.NewFocus is MenuItem item ? menu.Items.Contains(item) : ReferenceEquals(e.NewFocus, menu))) return false;
        RoutedEventHandler closed = null;
        closed = (_, _) =>
        {
            menu.Closed -= closed;
            // WPF gives the focus back after the menu has closed.
            box.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => { if (!box.IsKeyboardFocusWithin) left(); });
        };
        menu.Closed += closed;
        return true;
    }
}
