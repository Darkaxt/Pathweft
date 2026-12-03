using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Key = System.Windows.Input.Key;

namespace FileExplorer.StartMenu;

/// SAB-12 (S86): StartAllBack's cascading menus (All Programs, and a right-column item shown as a menu) drawn as
/// Windows' classic menus in the Start menu's own glass and colours: rows 22 pixels apart filling one column after
/// another as tall as the screen, never a scrollbar. A folder opens its own menu beside it after the menu show delay.
/// The menus never take the foreground, so the Start menu keeps the keyboard and hands them its keys.
internal sealed class StartMenuCascade : Window
{
    const double RowHeight = 22, Pad = 3;
    readonly StartMenuWindow host;
    readonly int iconSize;
    readonly bool openFolders;
    readonly WrapPanel rows = new() { Orientation = Orientation.Vertical, Margin = new Thickness(Pad) };
    readonly DispatcherTimer hover = new() { Interval = TimeSpan.FromMilliseconds(Math.Max(1, SystemParameters.MenuShowDelay)) };
    Action hoverAction;
    StartMenuCascade child, outer;
    bool glazed;
    SkinButton childRow, selected;

    /// The row this menu opened from: All Programs or a right-column item in the Start menu, or a parent menu's folder.
    internal UIElement Anchor { get; }
    /// The innermost open menu, the one the keys move in.
    internal StartMenuCascade Deepest => child?.Deepest ?? this;

    internal StartMenuCascade(StartMenuWindow host, UIElement anchor, IReadOnlyList<Entry> list, int iconSize, bool openFolders)
    {
        this.host = host; Anchor = anchor; this.iconSize = iconSize; this.openFolders = openFolders;
        WindowStyle = WindowStyle.None; AllowsTransparency = false; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; Topmost = true; ShowActivated = false; Focusable = false;
        FontFamily = new FontFamily("Segoe UI"); FontSize = 12;
        AutomationProperties.SetName(this, anchor is FrameworkElement { Tag: Entry named } ? named.Name : "All Programs");
        Content = rows;
        hover.Tick += (_, _) => { hover.Stop(); hoverAction?.Invoke(); };
        foreach (var e in list) rows.Children.Add(Row(e));
        if (list.Count == 0) rows.Children.Add(new TextBlock { Text = "(Empty)", Margin = new Thickness(28, 3, 28, 3), Foreground = host.Skin.Muted });
    }

    SkinButton Row(Entry e)
    {
        var skin = host.Skin;
        var row = new SkinButton(SkinButton.Area.LeftItem, skin)
        {
            Tag = e, ToolTip = e.Tip, Height = Math.Max(RowHeight, iconSize + 6), Padding = new Thickness(6, 0, 0, 0),
            Foreground = skin.LeftText, Focusable = false,
        };
        var content = new DockPanel();
        // every row keeps the arrow's room, so the names line up and none runs into a folder's arrow
        var arrow = new Border { Width = 22, Child = e.Children != null ? host.Arrow(SkinButton.Area.LeftItem) : null };
        DockPanel.SetDock(arrow, Dock.Right); content.Children.Add(arrow);
        var image = new Image { Width = iconSize, Height = iconSize, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(image);
        var text = new TextBlock { Text = e.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 380 };
        if (e.New) { text.FontWeight = FontWeights.SemiBold; row.Background = skin.NewFill; }
        content.Children.Add(text);
        row.Content = content;
        AutomationProperties.SetName(row, e.Name);
        host.LoadIcon(image, e, iconSize);
        row.Click += (_, _) => Choose(row, e, keyboard: false);
        // as in the menu itself, the hot item's large icon takes the user picture's place (SAB-12)
        row.MouseEnter += (_, _) => host.ShowItemIcon(e, row);
        row.MouseLeave += (_, _) => { if (host.pictureFor == row) host.RestorePicture(); };
        row.MouseEnter += (_, _) =>
        {
            Select(row);
            if (e.Children != null) Hover(() => OpenChild(row, e, false));
            else if (child != null) Hover(CloseChild);
            else hover.Stop();
        };
        if (e.Kind != EntryKind.Command) row.ContextMenu = host.ItemMenu(e);
        return row;
    }

    void Hover(Action action) { hoverAction = action; hover.Stop(); hover.Start(); }

    void Select(SkinButton row)
    {
        if (selected == row) return;
        if (selected != null && selected != childRow) selected.Selected = false;
        selected = row;
        if (row != null) row.Selected = true;
    }

    /// A program or command starts; a folder opens beside its row (from the keyboard, with its first row chosen), or for
    /// a right-column menu's folder clicked, in Pathweft as Windows opens it.
    void Choose(SkinButton row, Entry e, bool keyboard)
    {
        hover.Stop();
        if (e.Children == null) host.Launch(e);
        else if (openFolders && e.Target != null && !keyboard) host.Launch(e);
        else OpenChild(row, e, keyboard);
    }

    async void OpenChild(SkinButton row, Entry e, bool selectFirst)
    {
        if (child != null && childRow == row) { if (selectFirst) child.SelectFirst(); return; }
        CloseChild();
        childRow = row; row.Selected = true;
        IReadOnlyList<Entry> list;
        try { list = await ShellWorker.Run(e.Children); }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidOperationException) { list = []; }
        if (childRow != row || !IsVisible) return;
        child = new StartMenuCascade(host, row, list, iconSize, openFolders) { outer = this };
        // reaching the open menu keeps it open, whatever rows the pointer crossed on the way
        child.MouseEnter += (_, _) => { hover.Stop(); Select(row); };
        child.ShowBeside();
        if (selectFirst) child.SelectFirst();
    }

    void CloseChild()
    {
        if (child != null) { child.CloseAll(); child = null; }
        if (childRow != null) { if (childRow != selected) childRow.Selected = false; childRow = null; }
    }

    /// This menu and the ones open beside it, closed.
    internal void CloseAll()
    {
        hover.Stop();
        CloseChild();
        Close();
    }

    /// SAB-23: the All Programs menu put away to be shown again as it is: its folders' menus closed, no row chosen.
    internal void HideAll()
    {
        hover.Stop();
        CloseChild();
        Select(null);
        Hide();
    }

    internal void SelectFirst() => Select(Rows().FirstOrDefault());

    IEnumerable<SkinButton> Rows() => rows.Children.OfType<SkinButton>();

    /// The Start menu's keys while a menu is open: Up and Down move, Right and Enter open a folder, Enter starts a
    /// program, Left and Escape close the innermost menu (the Start menu itself closes the outermost).
    internal bool Press(Key key)
    {
        var c = Deepest;
        switch (key)
        {
            case Key.Down or Key.Up:
                var list = c.Rows().ToList();
                if (list.Count == 0) return true;
                int at = c.selected == null ? -1 : list.IndexOf(c.selected);
                int next = key == Key.Down ? (at + 1) % list.Count : at <= 0 ? list.Count - 1 : at - 1;
                c.Select(list[next]);
                return true;
            case Key.Right:
                if (c.selected?.Tag is Entry { Children: not null } folder) c.OpenChild(c.selected, folder, true);
                return true;
            case Key.Enter:
                if (c.selected?.Tag is Entry chosen) c.Choose(c.selected, chosen, keyboard: true);
                return true;
            case Key.Left or Key.Escape when c.outer != null:
                c.outer.CloseChild();
                return true;
        }
        return false;
    }

    /// Beside its row on the row's monitor: to its right, or to its left where the right has no room; its top at the
    /// row's, raised as far as it must to fit. Its columns are as tall as the monitor, as Windows' menus are.
    internal void ShowBeside()
    {
        var handle = new WindowInteropHelper(this) { Owner = host.Handle }.EnsureHandle();
        if (!glazed)
        {
            glazed = true;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x80 | 0x08000000); // tool window, never activated
            HwndSource.FromHwnd(handle).CompositionTarget.BackgroundColor = Colors.Transparent;
            var all = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(handle, ref all);
            host.Skin.ApplyGlass(handle);
        }

        var dpi = VisualTreeHelper.GetDpi(Anchor);
        var a = Anchor.PointToScreen(new Point(0, 0));
        var size = Anchor.RenderSize;
        var anchor = new Rect(a.X, a.Y, size.Width * dpi.DpiScaleX, size.Height * dpi.DpiScaleY);
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromPoint(new POINT { X = (int)anchor.X, Y = (int)anchor.Y }, 2), ref info);
        var m = info.Monitor;

        // the columns: as tall as the monitor, each as wide as the widest row so they line up
        rows.MaxHeight = (m.Bottom - m.Top) / dpi.DpiScaleY - 2 * Pad;
        double widest = 0;
        foreach (var row in Rows()) { row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); widest = Math.Max(widest, row.DesiredSize.Width); }
        if (widest > 0) rows.ItemWidth = Math.Ceiling(widest);
        rows.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Width = rows.DesiredSize.Width; Height = rows.DesiredSize.Height;
        double w = Width * dpi.DpiScaleX, h = Height * dpi.DpiScaleY;

        double x = anchor.Right;
        if (x + w > m.Right && anchor.Left - w >= m.Left) x = anchor.Left - w;
        x = Math.Max(m.Left, Math.Min(x, m.Right - w));
        double y = anchor.Top - Pad * dpi.DpiScaleY;
        y = Math.Max(m.Top, Math.Min(y, m.Bottom - h));
        Show();
        SetWindowPos(handle, (IntPtr)(-1), (int)Math.Round(x), (int)Math.Round(y), (int)Math.Ceiling(w), (int)Math.Ceiling(h), 0x0010); // topmost, no activate
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int Left, Right, Top, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public StartMenuHost.RECT Monitor, Work; public uint Flags; }
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS margins);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
}
