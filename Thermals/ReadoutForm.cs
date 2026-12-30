using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace FileExplorer.Thermals;

// The taskbar readout window, its menu renderer and the native calls it uses (split from ThermalsHost.cs, audit issue 146).

/// THERM-05: the borderless per-pixel-alpha strip on the taskbar, left of the notification area.
internal sealed class ReadoutForm : Form
{
    // Shell windows that cover the whole screen without being a full-screen app.
    static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "ForegroundStaging", "MultitaskingViewFrame",
    };
    sealed record Line(ThermalsDevice Device, ThermalsMetric[] Fields);
    sealed record Block(float LabelX, Line[] Lines, float[] ColumnRights, float[] ColumnWidths);

    readonly ThermalsHost host;
    readonly System.Windows.Forms.Timer placement = new() { Interval = 250 };
    readonly ToolTip tip = new();
    readonly ReadoutNative.WinEventDelegate onForeground;
    IntPtr foregroundHook;
    Rectangle taskbar;
    int dpi = 96;
    bool needsLayout = true, light = ReadoutNative.LightTheme(), hover, dragging, dragMoved;
    int dragStartCursor, dragStartLeft;
    Size size;
    Point pos;
    Font labelFont, valueFont;
    List<Block> blocks = [];
    Color? surface;

    static readonly StringFormat LeftFormat = MakeFormat(StringAlignment.Near), RightFormat = MakeFormat(StringAlignment.Far);

    internal ReadoutForm(ThermalsHost host)
    {
        this.host = host;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Text = "Pathweft thermals";
        AccessibleName = "CPU, GPU and cooler readout";
        AccessibleRole = AccessibleRole.Indicator;
        onForeground = (_, _, _, _, _, _, _) => UpdatePlacement();
        placement.Tick += (_, _) => UpdatePlacement();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= ReadoutNative.WS_EX_LAYERED | ReadoutNative.WS_EX_TOOLWINDOW | ReadoutNative.WS_EX_NOACTIVATE | ReadoutNative.WS_EX_TOPMOST;
            return cp;
        }
    }
    protected override bool ShowWithoutActivation => true;

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        UpdatePlacement();
        // Clicking the taskbar raises it above us: topmost again at once instead of at the next timer tick.
        foregroundHook = ReadoutNative.SetWinEventHook(ReadoutNative.EVENT_SYSTEM_FOREGROUND, ReadoutNative.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, onForeground, 0, 0, 0);
        placement.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        placement.Stop(); placement.Dispose();
        if (foregroundHook != IntPtr.Zero) ReadoutNative.UnhookWinEvent(foregroundHook);
        tip.Dispose(); labelFont?.Dispose(); valueFont?.Dispose();
        base.OnFormClosed(e);
    }

    internal void ApplySettings() { needsLayout = true; UpdatePlacement(); Show(); }

    /// A new reading (or the cooler, or the stability dot): the tooltip and the picture.
    internal new void Show()
    {
        if (IsDisposed) return;
        // Verification draws the strip (SnapshotForVerification) without putting it on the taskbar.
        if (!Visible && !IsHandleCreated) { if (ThermalsHost.LaunchesForVerificationOff) base.Show(); return; }
        light = ReadoutNative.LightTheme();
        var r = host.Reading; var cooler = host.Cooler;
        string text = $"CPU  {ThermalsMetrics.Temp(r.CpuTemp, host.Settings.Fahrenheit)}  {ThermalsMetrics.Percent(r.CpuLoad)}\nGPU  {ThermalsMetrics.Temp(r.GpuTemp, host.Settings.Fahrenheit)}  {ThermalsMetrics.Percent(r.GpuLoad)}\n{cooler.Name}  {cooler.Detail}";
        if (host.Status is { } status) text += "\n" + status;
        if (tip.GetToolTip(this) != text) tip.SetToolTip(this, text);
        AccessibleDescription = text;
        Render();
    }

    // ------------------------------------------------------------------ placement

    void UpdatePlacement()
    {
        if (IsDisposed || !IsHandleCreated) return;
        IntPtr tray = ReadoutNative.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero || !ReadoutNative.GetWindowRect(tray, out var rc)) { Visible = false; return; }
        var bar = rc.ToRectangle();
        var monitor = Screen.FromRectangle(bar).Bounds;
        // PC-22: a side taskbar (vertical) never hosts the horizontal strip.
        if (bar.Width <= 0 || bar.Height <= 0 || bar.Width <= bar.Height) { Visible = false; return; }
        int barDpi = (int)ReadoutNative.GetDpiForWindow(tray);
        if (barDpi == 0) barDpi = 96;
        bool relayout = needsLayout || barDpi != dpi || bar.Height != taskbar.Height;
        taskbar = bar;
        if (relayout) { dpi = barDpi; needsLayout = false; Relayout(); }
        // PC-22: an auto-hidden, side, too-narrow taskbar or a full-screen game or video: stay away.
        if (!FitsTaskbar(bar, monitor, size, dpi) || FullscreenActive(monitor)) { Visible = false; return; }
        var next = new Point(dragging ? pos.X : ComputeX(tray), bar.Top + (bar.Height - size.Height) / 2);
        var tint = ReadoutNative.SurfaceColor(tray, dpi, light, surface);
        bool changed = tint != surface;
        surface = tint;
        if (relayout || next != pos || changed) { pos = next; Render(); }
        // Our own menu overlaps us: don't jump above it.
        if (!host.Menu.Visible) ReadoutNative.SetWindowPos(Handle, ReadoutNative.HWND_TOPMOST, 0, 0, 0, 0, ReadoutNative.SWP_NOMOVE | ReadoutNative.SWP_NOSIZE | ReadoutNative.SWP_NOACTIVATE);
        Visible = true;
    }

    int ComputeX(IntPtr tray)
    {
        Rectangle? notify = null;
        IntPtr area = ReadoutNative.FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
        if (area != IntPtr.Zero && ReadoutNative.GetWindowRect(area, out var nr)) notify = nr.ToRectangle();
        return Place(taskbar, notify, host.Settings.OffsetFromRight, size.Width, dpi, ReadoutNative.TaskbarStrips(taskbar, Handle));
    }

    /// PC-22: only a horizontal, visible taskbar wide and tall enough for the strip can host the readout.
    internal static bool FitsTaskbar(Rectangle bar, Rectangle monitor, Size stripSize, int dpi)
    {
        if (bar.Width <= 0 || bar.Height <= 0 || bar.Width <= bar.Height) return false;
        var visible = Rectangle.Intersect(bar, monitor);
        int minHeight = (int)Math.Round(20 * dpi / 96.0);
        return visible.Height >= minHeight && visible.Width >= stripSize.Width && bar.Width >= stripSize.Width;
    }

    /// Left of the notification area (the ^, language and clock block), or the dragged offset from the right edge.
    /// Not dragged, it also steps left of strips other programs keep on the taskbar (owner 2026-12-14: the readout
    /// covered the LLM Coordinator status strip, which sits at the same place).
    internal static int Place(Rectangle taskbar, Rectangle? notify, int? offsetFromRight, int width, int dpi, IReadOnlyList<Rectangle> occupied = null)
    {
        int Px(int v) => (int)Math.Round(v * dpi / 96.0);
        int x = offsetFromRight is int offset ? taskbar.Right - Px(offset) - width
            : notify is { } nr && nr.Right > nr.Left && nr.Left > taskbar.Left + taskbar.Width / 2 ? nr.Left - width - Px(8)
            : taskbar.Right - width - Px(260);
        // each step moves left past one strip, so it ends after at most one pass per strip
        for (bool moved = offsetFromRight is null && occupied is { Count: > 0 }; moved;)
        {
            moved = false;
            foreach (var o in occupied)
                if (o.Left < x + width && o.Right > x) { x = o.Left - width - Px(8); moved = true; }
        }
        return Math.Clamp(x, taskbar.Left, Math.Max(taskbar.Left, taskbar.Right - width));
    }

    bool FullscreenActive(Rectangle monitor)
    {
        IntPtr fg = ReadoutNative.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == Handle || ShellClasses.Contains(ReadoutNative.ClassName(fg))) return false;
        if (!ReadoutNative.GetWindowRect(fg, out var r)) return false;
        return r.Left <= monitor.Left && r.Top <= monitor.Top && r.Right >= monitor.Right && r.Bottom >= monitor.Bottom;
    }

    // ------------------------------------------------------------------ drawing

    int Px(int v) => (int)Math.Round(v * dpi / 96.0);
    float Px(float v) => v * dpi / 96f;

    /// One line per device with a chosen metric, two lines per block, blocks side by side; each column is as wide as its
    /// metric's widest text, so the values never jitter.
    void Relayout()
    {
        var s = host.Settings;
        labelFont?.Dispose(); valueFont?.Dispose();
        labelFont = new Font("Segoe UI", Px(s.FontSize - 1f), FontStyle.Regular, GraphicsUnit.Pixel);
        valueFont = new Font("Segoe UI Semibold", Px((float)s.FontSize), FontStyle.Regular, GraphicsUnit.Pixel);
        var lines = Enum.GetValues<ThermalsDevice>()
            .Select(d => new Line(d, ThermalsMetrics.All.Where(m => m.Device == d && s.Metrics.Contains(m.Id)).ToArray()))
            .Where(l => l.Fields.Length > 0).ToList();
        if (lines.Count == 0) lines.Add(new Line(ThermalsDevice.Cpu, [ThermalsMetrics.All[0]]));
        using var probe = new Bitmap(1, 1);
        using var g = Graphics.FromImage(probe);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        float pad = Px(8f), gap = Px(7f), blockGap = Px(14f), x = pad;
        blocks = [];
        foreach (var pair in lines.Chunk(2))
        {
            float labelX = x;
            x += pair.Max(l => Glyph(l.Device) ? Px(14f) : Measure(g, ThermalsMetrics.Label(l.Device), labelFont));
            int columns = pair.Max(l => l.Fields.Length);
            var widths = new float[columns]; var rights = new float[columns];
            for (int c = 0; c < columns; c++)
            {
                int col = c;
                widths[c] = pair.Where(l => col < l.Fields.Length).Max(l => Measure(g, l.Fields[col].Template, valueFont));
                x += gap + widths[c];
                rights[c] = x;
            }
            blocks.Add(new Block(labelX, pair, rights, widths));
            x += blockGap;
        }
        x -= blockGap;
        size = new Size((int)Math.Ceiling(x + pad), Math.Max(Px(24), taskbar.Height));
    }

    static bool Glyph(ThermalsDevice d) => d is ThermalsDevice.Cpu or ThermalsDevice.Gpu or ThermalsDevice.Cooler;
    static float Measure(Graphics g, string text, Font font) => g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic).Width;

    void Render()
    {
        if (!IsHandleCreated || size.Width <= 0 || size.Height <= 0 || labelFont == null) return;
        using var bitmap = Draw();
        ReadoutNative.UpdateLayered(Handle, bitmap, pos);
    }

    Bitmap Draw()
    {
        var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        // Alpha 1 is invisible but keeps the whole strip clickable (alpha 0 would let clicks through).
        g.Clear(Color.FromArgb(1, 0, 0, 0));
        var bounds = new RectangleF(0, Px(4f), size.Width, Math.Max(1, size.Height - 2 * Px(4f)));
        if (surface is { } tint)
        {
            using var fill = new SolidBrush(tint);
            using var outline = Rounded(bounds, Px(4f));
            g.FillPath(fill, outline);
        }
        if (hover || dragging)
        {
            float inset = Math.Max(Px(2f), (size.Height - Px(40f)) / 2);
            using var path = surface != null ? Rounded(bounds, Px(4f)) : Rounded(new RectangleF(Px(1f), inset, size.Width - Px(2f), size.Height - 2 * inset), Px(5f));
            using var brush = new SolidBrush(light ? Color.FromArgb(22, 0, 0, 0) : Color.FromArgb(24, 255, 255, 255));
            g.FillPath(brush, path);
        }
        float rowOffset = Px(host.Settings.FontSize * 0.667f);
        foreach (var block in blocks)
            for (int i = 0; i < block.Lines.Length; i++)
                DrawLine(g, block, block.Lines[i], block.Lines.Length == 1 ? size.Height / 2f : size.Height / 2f + (i == 0 ? -rowOffset : rowOffset));
        // New serious stability events: a small red dot; the menu and the flyout say what they are.
        if (host.OpenStabilityEvents().Any(e => e.Serious))
        {
            float d = Px(6f);
            using var dot = new SolidBrush(Color.FromArgb(0xd0, 0x3b, 0x3b));
            g.FillEllipse(dot, size.Width - d - Px(3f), Px(6f), d, d);
        }
        return bitmap;
    }

    void DrawLine(Graphics g, Block block, Line line, float centerY)
    {
        float rowH = Px(host.Settings.FontSize + 4f), top = centerY - rowH / 2;
        Color text = light ? Color.FromArgb(255, 26, 26, 26) : Color.White;
        Color dim = light ? Color.FromArgb(150, 0, 0, 0) : Color.FromArgb(165, 255, 255, 255);
        if (Glyph(line.Device)) DrawGlyph(g, line.Device, new RectangleF(block.LabelX, centerY - Px(7f), Px(14f), Px(14f)), text);
        else
        {
            using var dimBrush = new SolidBrush(dim);
            string label = ThermalsMetrics.Label(line.Device);
            g.DrawString(label, labelFont, dimBrush, new RectangleF(block.LabelX, top, Measure(g, label, labelFont) + Px(4f), rowH), LeftFormat);
        }
        var reading = host.Reading; int? cooler = host.CoolerPercent;
        for (int c = 0; c < line.Fields.Length; c++)
        {
            var metric = line.Fields[c];
            using var brush = new SolidBrush(ValueColor(host.Settings, metric, reading, light) ?? text);
            var rect = new RectangleF(block.ColumnRights[c] - block.ColumnWidths[c] - Px(4f), top, block.ColumnWidths[c] + Px(4f), rowH);
            g.DrawString(metric.Format(reading, cooler, host.Settings.Fahrenheit), valueFont, brush, rect, RightFormat);
        }
    }

    /// The warn or hot colour of a CPU or GPU temperature past its threshold; null keeps the text colour.
    internal static Color? ValueColor(ThermalsSettings.Values settings, ThermalsMetric metric, HardwareReading reading, bool light)
    {
        if (settings.Thresholds(metric.Id) is not var (warn, hot) || ThermalsMetrics.Raw(metric, reading) is not { } v) return null;
        if (v >= hot) return light ? Color.FromArgb(196, 43, 28) : Color.FromArgb(255, 107, 107);
        if (v >= warn) return light ? Color.FromArgb(157, 93, 0) : Color.FromArgb(255, 200, 61);
        return null;
    }

    // Small monochrome device marks at the taskbar's DPI (taskbar-thermals DeviceGlyphs.cs).
    static void DrawGlyph(Graphics g, ThermalsDevice device, RectangleF bounds, Color color)
    {
        var saved = g.Save();
        g.TranslateTransform(bounds.X, bounds.Y);
        g.ScaleTransform(bounds.Width / 16f, bounds.Height / 16f);
        using var pen = new Pen(color, 1.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(color);
        if (device == ThermalsDevice.Cpu)
        {
            g.DrawRectangle(pen, 3.5f, 3.5f, 9, 9);
            g.DrawRectangle(pen, 6, 6, 4, 4);
            foreach (float p in new[] { 5f, 8f, 11f })
            {
                g.DrawLine(pen, p, 1, p, 3.5f); g.DrawLine(pen, p, 12.5f, p, 15);
                g.DrawLine(pen, 1, p, 3.5f, p); g.DrawLine(pen, 12.5f, p, 15, p);
            }
        }
        else if (device == ThermalsDevice.Gpu)
        {
            g.DrawRectangle(pen, 2, 4, 12, 8);
            g.DrawLine(pen, 1, 2, 1, 14);
            g.DrawLine(pen, 4, 12, 4, 14);
            g.DrawLine(pen, 6, 12, 6, 14);
            g.DrawEllipse(pen, 6, 5.8f, 4.4f, 4.4f);
            g.DrawLine(pen, 12, 6, 12, 10);
        }
        else
        {
            g.TranslateTransform(8, 8);
            for (int blade = 0; blade < 3; blade++)
            {
                using var path = new GraphicsPath();
                path.AddBezier(1.3f, -0.6f, 7, -7, -0.5f, -9, -1.2f, -3);
                path.AddBezier(-1.2f, -3, -1.5f, -1, -0.4f, -0.5f, 1.3f, -0.6f);
                g.FillPath(brush, path);
                g.RotateTransform(120);
            }
            g.FillEllipse(brush, -1.5f, -1.5f, 3, 3);
        }
        g.Restore(saved);
    }

    static StringFormat MakeFormat(StringAlignment alignment)
    {
        var f = (StringFormat)StringFormat.GenericTypographic.Clone();
        f.Alignment = alignment;
        f.LineAlignment = StringAlignment.Center;
        f.FormatFlags |= StringFormatFlags.NoWrap;
        return f;
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

#if DEBUG
    /// Verification: the strip as it would draw a reading at a scale and theme, without a taskbar.
    internal Bitmap SnapshotForVerification(int scaleDpi, bool lightTheme, Color? tint = null)
    {
        dpi = scaleDpi; light = lightTheme; surface = tint;
        taskbar = new Rectangle(0, 0, 1920, Px(48));
        Relayout();
        return Draw();
    }
    internal Size SizeForVerification => size;
    internal void DragForVerification(int fromX, int toX)
    {
        pos.X = fromX; dragging = true; dragMoved = true; pos.X = ClampX(toX); dragging = false;
        SaveOffset();
    }
#endif

    int ClampX(int x) => Math.Clamp(x, taskbar.Left, Math.Max(taskbar.Left, taskbar.Right - size.Width));

    void SaveOffset() => ThermalsSettings.Set("offset", (int)Math.Round((taskbar.Right - pos.X - size.Width) * 96.0 / dpi));

    // ------------------------------------------------------------------ mouse

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Render(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Render(); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        dragging = true; dragMoved = false;
        dragStartCursor = Cursor.Position.X; dragStartLeft = pos.X;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!dragging) return;
        int x = ClampX(dragStartLeft + Cursor.Position.X - dragStartCursor);
        // A few pixels of jitter during a click are not a drag.
        if (!dragMoved && Math.Abs(x - dragStartLeft) < Px(4)) return;
        if (x == pos.X) return;
        dragMoved = true;
        pos.X = x;
        ReadoutNative.SetWindowPos(Handle, ReadoutNative.HWND_TOPMOST, pos.X, pos.Y, 0, 0, ReadoutNative.SWP_NOSIZE | ReadoutNative.SWP_NOACTIVATE);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && dragging)
        {
            dragging = false;
            if (dragMoved)
            {
                try { SaveOffset(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                Render();
            }
            else { Render(); host.ToggleFlyout(); }
        }
        else if (e.Button == MouseButtons.Right)
        {
            // Without the foreground the menu would not close on a click elsewhere.
            ReadoutNative.SetForegroundWindow(Handle);
            host.Menu.Show(Cursor.Position);
        }
    }
}

/// The dark menu of taskbar-thermals (Back 43, Hot 65, Line 75).
/// Windows Forms draws disabled text in one gray of its own on every background: the lines that only tell something are drawn here.
internal class MenuRenderer(ProfessionalColorTable colors, Color told) : ToolStripProfessionalRenderer(colors)
{
    internal static MenuRenderer Light() => new(new(), SystemInformation.HighContrast ? SystemColors.GrayText : Color.FromArgb(96, 96, 96));

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        if (e.Item.Enabled) base.OnRenderItemText(e);
        else TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, told, e.TextFormat);
    }
}

internal sealed class DarkMenuRenderer : MenuRenderer
{
    internal DarkMenuRenderer() : base(new DarkColors(), Color.FromArgb(170, 170, 170)) => RoundedEdges = false;

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        if (e.Item.Enabled) e.TextColor = Color.White;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        if (e.Item?.Enabled != false) e.ArrowColor = Color.White; // black by itself, on every background
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        using var pen = new Pen(Color.White, Math.Max(1.5f, r.Height / 9f));
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawLines(pen, [
            new PointF(r.Left + r.Width * 0.18f, r.Top + r.Height * 0.52f),
            new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.76f),
            new PointF(r.Left + r.Width * 0.84f, r.Top + r.Height * 0.26f)]);
    }

    sealed class DarkColors : ProfessionalColorTable
    {
        static readonly Color Back = Color.FromArgb(43, 43, 43), Hot = Color.FromArgb(65, 65, 65), Line = Color.FromArgb(75, 75, 75);
        public override Color ToolStripDropDownBackground => Back;
        public override Color ImageMarginGradientBegin => Back;
        public override Color ImageMarginGradientMiddle => Back;
        public override Color ImageMarginGradientEnd => Back;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Hot;
        public override Color MenuItemSelected => Hot;
        public override Color MenuItemSelectedGradientBegin => Hot;
        public override Color MenuItemSelectedGradientEnd => Hot;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Back;
        public override Color CheckBackground => Back;
        public override Color CheckSelectedBackground => Hot;
        public override Color CheckPressedBackground => Hot;
    }
}

internal static class ReadoutNative
{
    internal const int WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    internal static readonly IntPtr HWND_TOPMOST = new(-1);
    internal const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, EVENT_SYSTEM_FOREGROUND = 0x3;

    internal static bool LightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int v && v != 0;
    }

    /// StartAllBack's separated tray segment draws its own surface under the tray: the readout matches it. Only the two
    /// layout values are read (LegacyTaskbar, TaskbarOneSegment); the ordinary taskbar needs no surface (null).
    internal static Color? SurfaceColor(IntPtr taskbar, int dpi, bool light, Color? previous)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\StartIsBack");
        if (key?.GetValue("LegacyTaskbar") is not int legacy || legacy != 1 || key.GetValue("TaskbarOneSegment") is not int one || one != 0) return null;
        return TryReadTrayBackground(taskbar, dpi, out var color) ? color : previous ?? (light ? Color.FromArgb(0xf9, 0xf9, 0xf9) : Color.FromArgb(0x1f, 0x1f, 0x1f));
    }

    /// Three empty tray-margin pixels, never an image or another window's contents; only while the pointer is away
    /// from the tray, its overflow is closed and the points belong to the taskbar.
    static bool TryReadTrayBackground(IntPtr taskbar, int dpi, out Color color)
    {
        color = default;
        var notify = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        if (notify == IntPtr.Zero || !GetWindowRect(notify, out var bounds) || !GetCursorPos(out var cursor)) return false;
        var area = bounds.ToRectangle();
        bool overflow = IsWindowVisible(FindWindow("NotifyIconOverflowWindow", null)) || IsWindowVisible(FindWindow("TopLevelWindowForOverflowXamlIsland", null));
        if (area.Width <= 0 || area.Height <= 0 || overflow || area.Contains(cursor.X, cursor.Y)) return false;
        int x = bounds.Left + (int)Math.Round(4f * dpi / 96f);
        var points = new[] { 1, 2, 3 }.Select(n => new POINT { X = x, Y = bounds.Top + (bounds.Bottom - bounds.Top) * n / 4 }).ToArray();
        if (points.Any(p => GetAncestor(WindowFromPoint(p), 2) != taskbar)) return false;
        IntPtr dc = GetDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return false;
        try
        {
            var pixels = points.Select(p => GetPixel(dc, p.X, p.Y)).ToArray();
            if (pixels.Any(p => p == uint.MaxValue)) return false;
            static int Median(IEnumerable<int> channel) => channel.Order().ElementAt(1);
            color = Color.FromArgb(Median(pixels.Select(p => (int)(p & 255))), Median(pixels.Select(p => (int)((p >> 8) & 255))), Median(pixels.Select(p => (int)((p >> 16) & 255))));
            return true;
        }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }

    internal static string ClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    /// The premultiplied picture onto the layered window at its position (copied row by row through a DIB section).
    internal static void UpdateLayered(IntPtr hwnd, Bitmap bitmap, Point pos)
    {
        int w = bitmap.Width, h = bitmap.Height;
        IntPtr screen = GetDC(IntPtr.Zero), memory = CreateCompatibleDC(screen);
        var header = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        IntPtr dib = CreateDIBSection(memory, ref header, 0, out IntPtr bits, IntPtr.Zero, 0), old = IntPtr.Zero;
        try
        {
            if (dib == IntPtr.Zero) return;
            var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var row = new byte[w * 4];
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                    Marshal.Copy(row, 0, bits + y * w * 4, row.Length);
                }
            }
            finally { bitmap.UnlockBits(data); }
            old = SelectObject(memory, dib);
            var dst = new POINT { X = pos.X, Y = pos.Y }; var src = new POINT();
            var extent = new SIZE { Cx = w, Cy = h };
            var blend = new BLENDFUNCTION { SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(hwnd, screen, ref dst, ref extent, memory, ref src, 0, ref blend, 2);
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(memory, old);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left, Top, Right, Bottom; public readonly Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom); }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int Cx, Cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
    internal delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindow(string className, string windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string windowName);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] internal static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventDelegate proc, uint process, uint thread, uint flags);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] static extern bool IsWindowVisible(IntPtr hwnd);
    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] static extern bool EnumWindows(EnumWindowsProc proc, IntPtr param);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    static readonly HashSet<string> NotStrips = new(StringComparer.Ordinal) { "Button", "tooltips_class32", "#32768", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };

    /// Small always-on-top tool windows other programs keep on the taskbar (status strips such as the LLM Coordinator's),
    /// not Pathweft's own windows, the Start button, tooltips or menus.
    internal static List<Rectangle> TaskbarStrips(Rectangle taskbar, IntPtr own)
    {
        var strips = new List<Rectangle>();
        uint self = (uint)Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            if (h == own || !IsWindowVisible(h)) return true;
            long ex = GetWindowLongPtr(h, -20).ToInt64();
            if ((ex & (WS_EX_TOPMOST | WS_EX_TOOLWINDOW)) != (WS_EX_TOPMOST | WS_EX_TOOLWINDOW)) return true;
            if (!GetWindowRect(h, out var rc)) return true;
            var r = rc.ToRectangle();
            if (r.Width <= 0 || r.Width >= taskbar.Width / 3 || r.Top < taskbar.Top - 4 || r.Bottom > taskbar.Bottom + 4 || r.Right <= taskbar.Left || r.Left >= taskbar.Right) return true;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == self || NotStrips.Contains(ClassName(h))) return true;
            strips.Add(r);
            return true;
        }, IntPtr.Zero);
        return strips;
    }
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, ref POINT dstPoint, ref SIZE size, IntPtr src, ref POINT srcPoint, int key, ref BLENDFUNCTION blend, int flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER header, uint usage, out IntPtr bits, IntPtr section, uint offset);
}
