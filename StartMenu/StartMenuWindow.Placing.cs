using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileExplorer.Search;

namespace FileExplorer.StartMenu;

// Opening, placing, fading and fitting the menu (split from StartMenuWindow.cs, audit issue 144).
internal sealed partial class StartMenuWindow
{
    // ---- opening and placing (S6a) ----

    internal void Toggle(StartMenuHost.Trigger trigger, StartMenuHost.Orb orb)
    {
        // Ctrl+Alt+Space on the open menu goes to its search box rather than closing it (SAB-09)
        if (IsVisible && fade >= 0 && trigger == StartMenuHost.Trigger.Search) { BringToFront(handle); search.Focus(); Keyboard.Focus(search); search.SelectAll(); return; }
        if (IsVisible && fade >= 0) { Dismiss(trigger != StartMenuHost.Trigger.Orb); return; }
        // SAB-16 (owner 2026-12-01: "for a second everything loaded empty"): the first opening after the helper starts
        // waits for the lists and their icons rather than showing an empty menu; pressed again meanwhile, it stays closed
        if (!listed.Task.IsCompleted)
        {
            bool first = waiting == null;
            waiting = first ? (trigger, orb) : null;
            if (first) OpenWhenListed();
            return;
        }
        // opened again while it fades out: the fade turns round from the alpha it reached (the window stays layered and
        // shown; fade stays non-zero until StartFade so WPF keeps the layered style)
        double from = 0;
        if (fade < 0 && Animated()) { from = FadeAlpha(); CompositionTarget.Rendering -= FadeFrame; }
        else if (fade < 0) EndFade();
        openedBy = trigger; openedAt = orb;
        previous = GetForegroundWindow();
        search.Text = "";
        Notice(null); ShowHome();
        Place(orb);
        if (!IsVisible) skin.ApplyGlass(handle, anew: true);
        Rest(); // before Show: showing reports the row under the pointer as entered
        if (Animated()) StartFade(1, from);
        Show();
        PlacePicture();
        BringToFront(handle);
        search.Focus();
        Keyboard.Focus(search);
        StartMenuHost.WriteState();
        _ = Refresh();
    }

    readonly TaskCompletionSource listed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    (StartMenuHost.Trigger Trigger, StartMenuHost.Orb Orb)? waiting;
    async void OpenWhenListed()
    {
        await listed.Task;
        if (waiting is { } w) { waiting = null; Toggle(w.Trigger, w.Orb); }
    }

    /// SAB-13 (owner 2026-11-30: "it doesn't know when to autodismiss it, clicking outside still leaves it focused"): a
    /// press outside the Start menu, its cascading menus, picture, context menus and tooltips closes them all, as a press
    /// outside Windows' menu does, whether or not the menu still has the foreground (the mouse hook reports every press).
    internal void PressedAt(int x, int y)
    {
        if (!IsVisible) return;
        var root = GetAncestor(WindowFromPoint(new POINT { X = x, Y = y }), 2); // GA_ROOT
        for (var w = root; w != IntPtr.Zero; w = GetWindow(w, 4)) if (w == handle) return; // the menu and the windows it owns
        if (root != IntPtr.Zero && HwndSource.FromHwnd(root)?.RootVisual is { } visual && visual is not Window) return; // its popups
        Dismiss(false);
    }

    /// Esc and the Win key give the foreground back to the window that had it, as Windows' menu does; a click elsewhere
    /// has already moved it.
    void Dismiss(bool restore)
    {
        if (!IsVisible || fade < 0) return;
        hover.Stop();
        searching?.Cancel();
        CloseCascade();
        if (handle != IntPtr.Zero && Animated()) StartFade(-1, fade > 0 ? FadeAlpha() : 1); // hidden when the fade ends
        else CloseNow();
        if (restore && previous != IntPtr.Zero && IsWindow(previous)) SetForegroundWindow(previous);
        previous = IntPtr.Zero;

        void CloseNow() { Hide(); picture.Hide(); HideJump(); pictureFor = null; picture.ShowIcon(null); }
    }

    // ---- fading in and out (S91) ----

    /// SAB-15 (found by the S90 analysis of StartAllBack): as StartAllBack's, the whole menu, glass included, fades in
    /// over 135 ms when it opens and out over 105 ms when it closes, linearly, the user picture with it; frames follow
    /// the display's refresh, under the same conditions as SAB-14 (Animated). StartAllBack sets its menu window's alpha
    /// (SetLayeredWindowAttributes); so does this, the window layered only while it fades, so that otherwise it stays the
    /// ordinary window DWM rounds and edges. A closing fade lets clicks through and leaves the menu closed (IsOpen) at
    /// once; a fade turned round continues from the alpha it had reached.
    int fade; // 1 fading in, -1 fading out, 0 none
    double fadeFrom;
    readonly System.Diagnostics.Stopwatch fadeClock = new();
    const double FadeInMs = 135, FadeOutMs = 105;

    void StartFade(int direction, double from)
    {
        fade = direction; fadeFrom = from;
        SetWindowLong(handle, -20, (GetWindowLong(handle, -20) & ~0x20) | 0x80000 | (direction < 0 ? 0x20 : 0)); // layered; transparent to clicks when closing
        Alpha(from);
        InvalidateRect(handle, IntPtr.Zero, true); // WPF draws into the layered surface
        fadeClock.Restart();
        CompositionTarget.Rendering -= FadeFrame;
        CompositionTarget.Rendering += FadeFrame;
    }

    double FadeAlpha()
    {
        double ms = fadeClock.Elapsed.TotalMilliseconds;
        return fade > 0 ? Math.Min(1, fadeFrom + ms / FadeInMs) : Math.Max(0, fadeFrom - ms / FadeOutMs);
    }

    void Alpha(double a)
    {
        SetLayeredWindowAttributes(handle, 0, (byte)Math.Round(a * 255), 2); // LWA_ALPHA
        picture.Opacity = a;
    }

    void FadeFrame(object sender, EventArgs e)
    {
        double a = FadeAlpha();
        Alpha(a);
        if (fade > 0 ? a >= 1 : a <= 0) EndFade();
    }

    void EndFade()
    {
        if (fade == 0) return;
        CompositionTarget.Rendering -= FadeFrame;
        bool closing = fade < 0;
        if (closing) { Hide(); picture.Hide(); }
        fade = 0;
        // an ordinary window again, drawn again by WPF
        SetWindowLong(handle, -20, GetWindowLong(handle, -20) & ~(0x80000 | 0x20));
        InvalidateRect(handle, IntPtr.Zero, true);
        picture.Opacity = 1;
        if (closing) { HideJump(); pictureFor = null; picture.ShowIcon(null); }
    }

    /// Device pixels on the orb's monitor: first onto that monitor so a DPI change rescales the window, then its corner
    /// against the orb on the taskbar's side, kept inside the monitor's work area.
    void Place(StartMenuHost.Orb orb, bool onMonitor = false)
    {
        Fit();
        var area = WorkArea(orb);
        if (!onMonitor) SetWindowPos(handle, IntPtr.Zero, area.Left, area.Top, 0, 0, 0x0001 | 0x0004 | 0x0010); // no size, no z-order, no activate
        GetWindowRect(handle, out var now);
        // never taller or wider than the space beside the taskbar, so it never covers the orb that closes it
        int w = Math.Min(now.Right - now.Left, area.Right - area.Left), h = Math.Min(now.Bottom - now.Top, area.Bottom - area.Top);
        int x, y;
        if (orb == null) { x = area.Left; y = area.Bottom - h; }
        else
        {
            var bar = orb.Taskbar; var b = orb.Rect;
            bool vertical = bar.Bottom - bar.Top > bar.Right - bar.Left;
            // StartAllBack's Default floats a little in from the screen's edge along the taskbar
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int gap = (int)Math.Round(skin.EdgeGap * scale);
            // SAB-22 (owner 2026-12-02: "the start menu is not that centered"): with the taskbar's icons centred (the orb
            // well in from the taskbar's start), StartAllBack centres the menu on the monitor; the jump list's widening
            // then grows it to the right from there, as it does from the orb
            if (!vertical && b.Left - bar.Left > (bar.Right - bar.Left) / 4)
                x = (area.Left + area.Right) / 2 - (w - (int)Math.Round(skin.JumpWiden * widened * scale)) / 2;
            else x = b.Left + gap;
            // ... and above a bottom taskbar by the same gap (measured beside StartAllBack in the guest, S112)
            if (!vertical && bar.Top > area.Top) y = bar.Top - h - gap;                      // bottom
            else if (!vertical) y = bar.Bottom;                                               // top
            else if (bar.Left > area.Left) { x = bar.Left - w; y = b.Top + gap; }            // right
            else { x = bar.Right; y = b.Top + gap; }                                         // left
        }
        x = Math.Max(area.Left, Math.Min(x, area.Right - w));
        y = Math.Max(area.Top, Math.Min(y, area.Bottom - h));
        SetWindowPos(handle, (IntPtr)(-1), x, y, w, h, 0x0010); // topmost, no activate
    }

    /// The user picture above the panel, centred on the right column and rising above the panel's top edge by the
    /// style's amount; shown with the menu, over it.
    void PlacePicture()
    {
        if (!IsVisible || !options.UserPicture || handle == IntPtr.Zero) { picture.Hide(); return; }
        GetWindowRect(handle, out var menu);
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int size = (int)Math.Round(skin.PictureFrame * scale);
        double centre = skin.PictureCentre + skin.JumpWiden / 2 * widened;
        int x = menu.Left + (int)Math.Round((centre - skin.PictureFrame / 2) * scale), y = menu.Top - (int)Math.Round(skin.PictureRise * scale);
        if (!picture.IsVisible) picture.Show();
        var h = new WindowInteropHelper(picture).Handle;
        SetWindowPos(h, (IntPtr)(-1), x, y, size, size, 0x0010); // topmost, no activate
    }

    /// The rows just read need another size than the menu was opened with (its first opening, a new recent program,
    /// another style): placed again, so the program list never scrolls while StartAllBack's would not.
    void Refit()
    {
        if (!IsVisible || handle == IntPtr.Zero) return;
        if (Width == MenuWidth && (left.Content != home || right.Content != places || Math.Abs(Height - Math.Max(skin.MinHeight, NaturalHeight())) < 0.5)) return;
        Place(openedAt);
        PlacePicture();
    }

    /// The menu's width: the style's, wider while a jump list fills the right column, as StartAllBack's.
    double MenuWidth => skin.Width + skin.JumpWiden * widened;

    /// SAB-14 (owner 2026-11-30: "the panels in StartAllBack transition between narrow and wide views, Pathweft just
    /// changes the value without any transtion animation"): as StartAllBack's, a change of view (a jump list, search,
    /// the in-place All Programs) fades the old view out over the new one for 202 ms, linearly, while the menu widens
    /// or narrows to the new width from its anchored edge, the user picture sliding with the right column. Frames
    /// follow the display's refresh. Only with Windows' taskbar and client-area animations on and high contrast off;
    /// otherwise the view changes at once. Changes made in the same frame share one transition; a change during one
    /// starts from where it stands. widenTo: 1 wide, 0 narrow, null unchanged.
    void Transition(double? widenTo, Action change)
    {
        if (!IsVisible || handle == IntPtr.Zero || !Animated())
        {
            if (transitioning) EndTransition();
            change();
            if (widenTo is { } to && to != widened) { widened = to; if (IsVisible) { Place(openedAt); PlacePicture(); } }
            return;
        }
        if (!transitioning || transitionDrawn)
        {
            // the picture of the view as it stands, mid-transition included
            var dpi = VisualTreeHelper.GetDpi(root);
            var shot = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX)), Math.Max(1, (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY)),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            shot.Render(root);
            fading.Source = shot; fading.Opacity = 1; fading.Visibility = Visibility.Visible;
            widenedFrom = widened;
            if (!transitioning) widenedTo = widened;
            transitionClock.Restart(); transitionDrawn = false;
            if (!transitioning) { transitioning = true; CompositionTarget.Rendering += TransitionFrame; }
        }
        if (widenTo is { } target) widenedTo = target;
        change();
    }

    static bool Animated()
    {
        if (SystemParameters.HighContrast || !SystemParameters.ClientAreaAnimation) return false;
        using var advanced = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        return advanced?.GetValue("TaskbarAnimations") is not int on || on != 0;
    }

    void TransitionFrame(object sender, EventArgs e)
    {
        if (!IsVisible) { EndTransition(); return; }
        transitionDrawn = true;
        // StartAllBack's step: (elapsed * 250 / 202 + 5) / 255, straight in time
        double a = Math.Min(1, (transitionClock.Elapsed.TotalMilliseconds * 250 / 202 + 5) / 255);
        fading.Opacity = 1 - a;
        if (widenedFrom != widenedTo)
        {
            widened = widenedFrom + (widenedTo - widenedFrom) * a;
            Place(openedAt, onMonitor: true); PlacePicture();
        }
        if (a >= 1) EndTransition();
    }

    void EndTransition()
    {
        CompositionTarget.Rendering -= TransitionFrame;
        transitioning = false;
        fading.Visibility = Visibility.Collapsed; fading.Source = null;
        if (widened != widenedTo) { widened = widenedTo; if (IsVisible) { Place(openedAt); PlacePicture(); } }
    }

    /// As tall as the pinned and recent programs need, never less than Windows 7's menu. SAB-18 (owner 2026-12-01:
    /// "you need to try to avoid all these resizing"): the height is the home view's; a jump list, search or the
    /// in-place All Programs takes that height and never makes the menu shorter or taller.
    void Fit()
    {
        Width = MenuWidth;
        double natural = NaturalHeight();
        if (left.Content == home && right.Content == places || homeHeight == 0)
            homeHeight = Math.Max(skin.MinHeight, natural);
        Height = homeHeight;
    }

    /// The panel's height for its contents, measured without a height limit. SAB-19 (owner 2026-12-02: "the all
    /// programs button increases in size by close to 20% after loading"): WPF arranges a grid with the measurement it
    /// last had, and a grid measured without a height limit gives the menu's spare height to the All Programs row (43.5
    /// instead of 28 after the programs were read); the panel is measured again in the window's height at the next
    /// layout pass.
    double NaturalHeight()
    {
        panel.Measure(new Size(MenuWidth, double.PositiveInfinity));
        double height = panel.DesiredSize.Height;
        root.InvalidateMeasure(); panel.InvalidateMeasure();
        return height;
    }

#if DEBUG
    /// S6c side-by-side check: the menu as the current settings make it, rendered to a PNG without being shown.
    internal async Task<int> RenderForVerification(string png)
    {
        handle = new WindowInteropHelper(this).EnsureHandle();
        await Refresh();
        Fit();
        var root = (FrameworkElement)Content;
        void Layout() { root.Measure(new Size(Width, Height)); root.Arrange(new Rect(0, 0, Width, Height)); root.UpdateLayout(); }
        Layout();
        await Task.Delay(3000); // the icons load on the Shell thread
        Layout();
        var dpi = VisualTreeHelper.GetDpi(root);
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(Width * dpi.DpiScaleX), (int)Math.Ceiling(Height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(root);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bmp));
        using (var f = File.Create(png)) encoder.Save(f);
        File.WriteAllLines(png + ".jumps.txt", pinned.Concat(recent).Select(e => e.Name + " | " + StartMenuShell.DiagnoseJumpList(e.Owner, e.Target, options.JumpListItems, options.TrackDocuments)));
        File.WriteAllText(png + ".txt", $"icon={options.ProgramIcon} power={options.PowerAction} glyphs={options.RightPaneGlyphs} picture={options.UserPicture} sort={options.SortOrder} pinned={pinned.Count} recent={recent.Count} dpi={dpi.PixelsPerInchX} jumplists={string.Join(",", pinned.Concat(recent).Where(withJumpList.Contains).Select(e => e.Name))} nojumplist={string.Join(",", pinned.Concat(recent).Where(e => !withJumpList.Contains(e)).Select(e => e.Name))}");
        return 0;
    }
#endif

    static StartMenuHost.RECT WorkArea(StartMenuHost.Orb orb)
    {
        var at = orb == null ? new POINT() : new POINT { X = (orb.Rect.Left + orb.Rect.Right) / 2, Y = (orb.Rect.Top + orb.Rect.Bottom) / 2 };
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromPoint(at, 2), ref info);
        return info.Work;
    }

    /// The hooks' input makes this process the last to have had input, which is what SetForegroundWindow asks; if
    /// Windows still refuses, one more unassigned-key tap from here, then attaching to the foreground thread.
    static void BringToFront(IntPtr h)
    {
        if (SetForegroundWindow(h) && GetForegroundWindow() == h) return;
        StartMenuHost.Tap(0xE8, false, 0xE8, true);
        if (SetForegroundWindow(h) && GetForegroundWindow() == h) return;
        uint other = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero), me = GetCurrentThreadId();
        if (other == 0 || other == me) return;
        AttachThreadInput(me, other, true);
        SetForegroundWindow(h);
        AttachThreadInput(me, other, false);
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS margins);
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public StartMenuHost.RECT Monitor, Work; public uint Flags; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out StartMenuHost.RECT r);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint command);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr h, IntPtr rect, bool erase);
}
