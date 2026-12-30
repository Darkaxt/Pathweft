using System.Threading;
using System.Windows.Forms;
using FileExplorer.Thermals;

namespace FileExplorer;

/// TRAY-01 (owner, 2026-12-22, with two Pathweft icons by the clock: "I don't think we need 2 icons", "And more when the widget
/// and that icon do the same"): the window's process and the helper each could put an icon in the notification area. The window's
/// is the one; the helper shows its own only while neither the taskbar readout nor the window's icon is there. Both sides see the
/// other through named events, which Windows drops with the process that made them.
internal static class TrayLink
{
    static string WindowIcon => @"Local\" + Program.PipeName + "-TrayIcon";
    static string QuickControls => @"Local\" + Program.PipeName + "-QuickControls";

    /// Held by the window's process for as long as its icon is shown.
    internal static EventWaitHandle AnnounceWindowIcon() => new(false, EventResetMode.ManualReset, WindowIcon);
    internal static bool WindowIconShown => Exists(WindowIcon, denied: true); // refused: an elevated Pathweft made it

    /// Held by the helper while thermals runs; the window's icon sets it to open the panel there.
    internal static EventWaitHandle ListenForQuickControls() => new(false, EventResetMode.AutoReset, QuickControls);
    internal static bool ThermalsRuns => Exists(QuickControls, denied: false); // refused: the panel could not be asked for either
    /// Asks the helper to open or close Quick controls; false when thermals does not run.
    internal static bool ToggleQuickControls()
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(QuickControls, out var open)) return false;
            Program.AllowSetForegroundWindow(-1); // the click was ours: the helper's panel may take the focus
            using (open) return open.Set();
        }
        catch (UnauthorizedAccessException) { return false; }
    }

    static bool Exists(string name, bool denied)
    {
        try { if (!EventWaitHandle.TryOpenExisting(name, out var e)) return false; e.Dispose(); return true; }
        catch (UnauthorizedAccessException) { return denied; }
    }

    /// The menus of both icons and of the readout, dark with a dark taskbar.
    internal static void Dress(ContextMenuStrip menu) => Dress(menu, ReadoutNative.LightTheme());

    internal static void Dress(ContextMenuStrip menu, bool light)
    {
        menu.Renderer = light ? MenuRenderer.Light() : new DarkMenuRenderer();
        foreach (ToolStripItem item in menu.Items) item.ForeColor = light ? System.Drawing.SystemColors.MenuText : System.Drawing.Color.White;
    }

    static NotifyIcon kept;

    /// A notice while the helper has no icon of its own. A passing one goes with its short-lived icon; one told only once (`stay`:
    /// a drive's errors, a crash) leaves a warning sign by the clock until it is clicked, which opens the Thermals page.
    internal static void Notice(string title, string text, ToolTipIcon kind, bool stay = false)
    {
        string tip = "Pathweft: " + title;
        if (tip.Length > 127) tip = tip[..127];
        if (stay)
        {
            if (kept == null)
            {
                kept = new NotifyIcon { Icon = System.Drawing.SystemIcons.Warning };
                void Seen() { DropNotice(); ThermalsHost.Route(ThermalsHost.PageRequest); }
                kept.BalloonTipClicked += (_, _) => Seen();
                kept.MouseClick += (_, _) => Seen();
            }
            kept.Text = tip; kept.Visible = true;
            kept.ShowBalloonTip(10_000, title, text, kind);
            return;
        }
        var icon = new NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath), Text = tip, Visible = true };
        var timer = new System.Windows.Forms.Timer { Interval = 10_000 };
        void End() { timer.Dispose(); icon.Dispose(); }
        icon.BalloonTipClosed += (_, _) => End();
        icon.BalloonTipClicked += (_, _) => End();
        timer.Tick += (_, _) => End();
        icon.ShowBalloonTip(6000, title, text, kind);
        timer.Start();
    }

    internal static void DropNotice() { kept?.Dispose(); kept = null; }
}
