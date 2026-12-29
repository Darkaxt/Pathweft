using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace FileExplorer;

/// Windows' own menu, built, shown and run on a ShellThread (#329). A menu belongs to a window of the thread that shows it, so it
/// gets a hidden one there. That window has no owner: one owned by Pathweft's would tie the two threads' input together, and a
/// hanging extension would hold the window again.
public static partial class ShellMenu
{
#if DEBUG
    /// Instead of opening the menu, in a hidden trial: the items, the shell's verbs and Pathweft's own commands, on the window's thread.
    internal static Action<IReadOnlyList<string>,IReadOnlyList<string>,IReadOnlyList<string>> InspectForVerification;
    internal static Action BuildingForVerification; // on the menu's thread, before the shell is asked
    internal static Task ShownForVerification = Task.CompletedTask; // the last menu, done when it closed
#endif

    /// Shows the menu for items (all in one folder) or, with none, the folder's background menu; done when it closed and its command ran.
    /// Gives the verb the user picked when Pathweft should handle it itself (e.g. "rename"), else null.
    /// `view`: Pathweft' View modes, as a View submenu at the top of the folder's menu, where Explorer has its own
    /// (the folder's menu from the shell has none: Explorer adds it from its window).
    /// `rename`: false where Pathweft has no in-place rename to offer (the sidebar's drives and folders), so Windows
    /// leaves Rename out instead of showing an item that does nothing.
    /// `top`: Pathweft' own commands above Windows' (a Quick access folder's Move up, Move down and Remove).
    /// `at`: where it opens, in screen pixels (the focused item, from the keyboard); else at the pointer.
    public static Task<string> ShowAsync(Window owner, string folder, IReadOnlyList<string> items, IReadOnlyList<(string Text, bool On, Action Run)> view = null, bool rename = true,
        IReadOnlyList<(string Text, Action Run)> top = null, (int X, int Y)? at = null)
    {
        var shown = Open(owner, folder, items, view, rename, top, at);
#if DEBUG
        ShownForVerification = shown;
#endif
        return shown;
    }

    static async Task<string> Open(Window owner, string folder, IReadOnlyList<string> items, IReadOnlyList<(string Text, bool On, Action Run)> view, bool rename,
        IReadOnlyList<(string Text, Action Run)> top, (int X, int Y)? at)
    {
        if (!CanShowItems(items)) return null;
        var host = Host.Of(owner);
        if (opening is { Over: false } same && same.Hwnd == host.Window) return null; // the menu key held down asks again and again
        opening?.End();
        POINT pt;
        if (at is { } point) pt = new POINT { X = point.X, Y = point.Y }; else GetCursorPos(out pt);
        List<string> verbs = null;
#if DEBUG
        var inspect = HiddenTrialPresentation.Enabled ? InspectForVerification : null;
        if (inspect != null) verbs = new();
#endif
        var wait = opening = new Opening(owner, host.Window);
        string verb;
        Action own;
        try { (verb, own) = await ShellThread.Run(() => Track(host, folder, items, view, rename, top, pt, wait, verbs)); }
        finally { wait.End(); }
#if DEBUG
        inspect?.Invoke(items, verbs, top?.Select(item => item.Text).ToArray() ?? Array.Empty<string>());
#endif
        own?.Invoke();
        return verb;
    }

    static Opening opening;

    /// From the right-click until the menu opens. The window works on meanwhile, so whoever clicked, typed or went to another
    /// window has moved on, and a late menu stays away instead of taking the keyboard.
    sealed class Opening
    {
        readonly Window owner;
        readonly MouseButtonEventHandler mouse;
        readonly KeyEventHandler key;
        volatile bool over;
        internal readonly IntPtr Hwnd, Front = GetForegroundWindow();
        internal bool Over => over;
        internal bool Late => over || GetForegroundWindow() != Front;

        internal Opening(Window owner, IntPtr hwnd)
        {
            this.owner = owner;
            Hwnd = hwnd;
            mouse = (_, _) => End();
            key = (_, e) => { if (!e.IsRepeat) End(); };
            owner.PreviewMouseDown += mouse;
            owner.PreviewKeyDown += key;
            Mouse.OverrideCursor ??= Cursors.AppStarting;
        }

        internal void End()
        {
            if (over) return;
            over = true;
            owner.PreviewMouseDown -= mouse;
            owner.PreviewKeyDown -= key;
            if (Mouse.OverrideCursor == Cursors.AppStarting) Mouse.OverrideCursor = null;
        }
    }

    /// The menu from start to end, on its own thread. `verbs`: only fill in the shell's verbs (a check), open nothing.
    static (string Verb, Action Own) Track(Host host, string folder, IReadOnlyList<string> items, IReadOnlyList<(string Text, bool On, Action Run)> view, bool rename,
        IReadOnlyList<(string Text, Action Run)> top, POINT pt, Opening wait, List<string> verbs)
    {
        var pidls = new List<IntPtr>();
        IntPtr menu = IntPtr.Zero;
        IContextMenu ctx = null;
        HwndSource source = null;
        try
        {
#if DEBUG
            BuildingForVerification?.Invoke();
#endif
            ctx = items.Count > 0 ? ItemsMenu(host.Window, items, pidls) : BackgroundMenu(host.Window, folder, pidls);
            if (ctx == null) return default;

            menu = CreatePopupMenu();
            uint flags = CMF_NORMAL | CMF_EXPLORE | (rename ? CMF_CANRENAME : 0);
            if (host.Extended) flags |= CMF_EXTENDEDVERBS;
            ctx.QueryContextMenu(menu, 0, FirstId, LastId, flags);
            var own = AddOwn(menu, view, top);
            if (verbs != null)
            {
                for (int index = 0; index < GetMenuItemCount(menu); index++)
                {
                    var entry = new MENUITEMINFO { cbSize = Marshal.SizeOf<MENUITEMINFO>(), fMask = MIIM_ID };
                    if (GetMenuItemInfo(menu, (uint)index, true, ref entry) && entry.wID >= FirstId && entry.wID <= LastId) verbs.Add(Verb(ctx, entry.wID - FirstId));
                }
                return default;
            }
            if (wait.Late) return default;

            // at the menu's place, so Windows sizes the menu for that screen
            source = new HwndSource(new HwndSourceParameters("Pathweft menu", 1, 1) { WindowStyle = WS_POPUP, ExtendedWindowStyle = WS_EX_TOOLWINDOW, PositionX = pt.X, PositionY = pt.Y });
            var ctx2 = ctx as IContextMenu2;
            var ctx3 = ctx as IContextMenu3;
            source.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg is WM_INITMENUPOPUP or WM_DRAWITEM or WM_MEASUREITEM or WM_MENUCHAR)
                {
                    if (ctx3 != null && ctx3.HandleMenuMsg2((uint)msg, w, l, out var result) == 0) { handled = true; return result; }
                    if (ctx2 != null && ctx2.HandleMenuMsg((uint)msg, w, l) == 0) { handled = true; return IntPtr.Zero; }
                }
                return IntPtr.Zero;
            });
            host.Ui.InvokeAsync(wait.End);
            SetForegroundWindow(source.Handle); // the menu gets the keyboard, and closes on a click elsewhere, only in the foreground
            int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.X, pt.Y, source.Handle, IntPtr.Zero);
            if (GetForegroundWindow() == source.Handle) SetForegroundWindow(wait.Front); // not when the user clicked another window

            if (cmd >= OwnFirst && cmd < OwnFirst + own.Count) return (null, own[cmd - (int)OwnFirst]);
            if (cmd < FirstId) return default; // dismissed
            var verb = Verb(ctx, (uint)(cmd - FirstId));
            if (verb is "rename") return (verb, null); // needs an in-place editor, which is ours
            // closing Pathweft lets a running command finish (Paste copies in here)
            Thread.CurrentThread.IsBackground = false;
            try { Invoke(host, ctx, cmd - (int)FirstId, folder, items, pt); }
            finally { Thread.CurrentThread.IsBackground = true; }
            return default;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or IOException or UnauthorizedAccessException) { return default; } // a broken shell extension or a drive that is gone shouldn't take the app down
        finally
        {
            source?.Dispose();
            if (menu != IntPtr.Zero) DestroyMenu(menu);
            if (ctx != null) Marshal.ReleaseComObject(ctx);
            foreach (var p in pidls) Marshal.FreeCoTaskMem(p);
        }
    }

    /// Pathweft' own items above the shell's: ids OwnFirst, OwnFirst + 1, ... past the shell's range.
    static List<Action> AddOwn(IntPtr menu, IReadOnlyList<(string Text, bool On, Action Run)> view, IReadOnlyList<(string Text, Action Run)> top)
    {
        var own = new List<Action>();
        if (view != null)
        {
            var sub = CreatePopupMenu(); // destroyed with the menu
            foreach (var (text, on, run) in view) { AppendMenu(sub, on ? MF_CHECKED : 0, (UIntPtr)(OwnFirst + own.Count), text); own.Add(run); }
            InsertMenu(menu, 0, MF_BYPOSITION | MF_POPUP, (UIntPtr)(ulong)sub, "&View");
            InsertMenu(menu, 1, MF_BYPOSITION | MF_SEPARATOR, UIntPtr.Zero, null);
        }
        if (top != null)
        {
            for (int i = 0; i < top.Count; i++) { InsertMenu(menu, i, MF_BYPOSITION, (UIntPtr)(OwnFirst + own.Count), top[i].Text); own.Add(top[i].Run); }
            InsertMenu(menu, top.Count, MF_BYPOSITION | MF_SEPARATOR, UIntPtr.Zero, null);
        }
        return own;
    }

    const int WS_POPUP = unchecked((int)0x80000000), WS_EX_TOOLWINDOW = 0x80;
}
