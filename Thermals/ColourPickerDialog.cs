using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer.Thermals;

// Colour input behavior ported from THRM frontend components/ControlPanel.tsx (695dfb5); window follows PromptDialog.
internal sealed class ColourPickerDialog : Window
{
    readonly Canvas square = new() { Width = 224, Height = 224, HorizontalAlignment = HorizontalAlignment.Center, Focusable = true, Background = Brushes.Transparent };
    readonly Border hueGradient = new() { Width = 224, Height = 224, IsHitTestVisible = false };
    readonly Border marker = new() { Width = 12, Height = 12, CornerRadius = new(6), BorderBrush = Brushes.White,
        BorderThickness = new(2), Background = Brushes.Black, IsHitTestVisible = false };
    readonly Slider hue = new() { Minimum = 0, Maximum = 359.999, SmallChange = 1, LargeChange = 15, Margin = new(0, 0, 0, 10) };
    readonly TextBox hex = new() { Width = 105, MaxLength = 7, VerticalContentAlignment = VerticalAlignment.Center };
    readonly Border sample = new() { Width = 34, Height = 23, CornerRadius = new(3), Margin = new(8, 0, 0, 0) };
    readonly Button ok = new() { Content = "OK", IsDefault = true, Tag = "on", Margin = new(8, 0, 0, 0) };
    double sat, val;
    bool updating;
    Color colour;
    bool accent;

    ColourPickerDialog(Window owner, Color initial)
    {
        Owner = owner; Title = "Light colour"; Width = 310; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false; Background = Brushes.Transparent;
        Foreground = MainWindow.Hex("#E8EEF6"); FontFamily = new("Segoe UI Variable Text, Segoe UI"); FontSize = 12;
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);
        var root = new Grid { Background = MainWindow.Tint() };
        var panel = new StackPanel { Margin = (Thickness)Application.Current.FindResource("AuxiliaryMargin") };
        root.Children.Add(panel); Content = root;
        AuxiliaryWindows.Prepare(this, root);
        void Label(string text) => panel.Children.Add(new TextBlock { Text = text, Margin = new(0, 4, 0, 4) });
        Label("Saturation and value");
        square.ClipToBounds = true;
        square.Children.Add(hueGradient);
        square.Children.Add(new Border { Width = 224, Height = 224, IsHitTestVisible = false,
            Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) });
        square.Children.Add(marker);
        AutomationProperties.SetName(square, "Saturation and value; use arrow keys to adjust");
        panel.Children.Add(square);
        square.MouseLeftButtonDown += (_, e) => { square.Focus(); square.CaptureMouse(); Pick(e.GetPosition(square)); };
        square.MouseMove += (_, e) => { if (square.IsMouseCaptured) Pick(e.GetPosition(square)); };
        square.MouseLeftButtonUp += (_, e) => { if (square.IsMouseCaptured) { Pick(e.GetPosition(square)); square.ReleaseMouseCapture(); } };
        square.KeyDown += (_, e) =>
        {
            double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? .1 : .01;
            switch (e.Key)
            {
                case Key.Left: sat = Math.Max(0, sat - step); break;
                case Key.Right: sat = Math.Min(1, sat + step); break;
                case Key.Down: val = Math.Max(0, val - step); break;
                case Key.Up: val = Math.Min(1, val + step); break;
                default: return;
            }
            e.Handled = true; RenderColour(true);
        };
        Label("Hue");
        AutomationProperties.SetName(hue, "Hue"); panel.Children.Add(hue);
        hue.ValueChanged += (_, _) => { if (!updating) RenderColour(true); };
        Label("Hex colour");
        var hexRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { hex, sample } };
        AutomationProperties.SetName(hex, "Hex colour, six digits"); panel.Children.Add(hexRow);
        hex.TextChanged += (_, _) =>
        {
            if (updating) return;
            string text = hex.Text.Trim().TrimStart('#');
            ok.IsEnabled = text.Length == 6 && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _);
            if (!ok.IsEnabled) return;
            LoadRgb(LightStripPreview.Hex(text)); RenderColour(false);
        };
        var windowsAccent = new Button { Content = "Windows accent colour", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 10, 0, 0) };
        windowsAccent.SetResourceReference(StyleProperty, "AuxiliaryAction");
        windowsAccent.Click += (_, _) => { accent = true; DialogResult = true; };
        panel.Children.Add(windowsAccent);
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 14, 0, 0) };
        foreach (var b in new[] { cancel, ok }) { b.SetResourceReference(StyleProperty, "AuxiliaryAction"); actions.Children.Add(b); }
        ok.Click += (_, _) => DialogResult = true;
        panel.Children.Add(actions);
        LoadRgb(initial); RenderColour(true);
    }

    void Pick(Point point)
    {
        sat = Math.Clamp(point.X / square.Width, 0, 1);
        val = 1 - Math.Clamp(point.Y / square.Height, 0, 1);
        RenderColour(true);
    }

    void LoadRgb(Color rgb)
    {
        double r = rgb.R / 255.0, g = rgb.G / 255.0, b = rgb.B / 255.0;
        val = Math.Max(r, Math.Max(g, b));
        double d = val - Math.Min(r, Math.Min(g, b));
        sat = val == 0 ? 0 : d / val;
        double angle = d == 0 ? hue.Value : 60 * (val == r ? (g - b) / d : val == g ? (b - r) / d + 2 : (r - g) / d + 4);
        updating = true;
        hue.Value = (angle + 360) % 360;
        updating = false;
        colour = rgb;
    }

    void RenderColour(bool writeHex)
    {
        hueGradient.Background = new LinearGradientBrush(Colors.White, Hsv(hue.Value, 1, 1), 0);
        Canvas.SetLeft(marker, Math.Clamp(sat * square.Width - 6, 0, square.Width - 12));
        Canvas.SetTop(marker, Math.Clamp((1 - val) * square.Height - 6, 0, square.Height - 12));
        if (writeHex)
        {
            colour = Hsv(hue.Value, sat, val);
            updating = true;
            hex.Text = $"#{colour.R:X2}{colour.G:X2}{colour.B:X2}";
            updating = false;
            ok.IsEnabled = true;
        }
        sample.Background = new SolidColorBrush(colour);
    }

    static Color Hsv(double hue, double saturation, double value)
    {
        double h = hue / 60, c = value * saturation, x = c * (1 - Math.Abs(h % 2 - 1)), m = value - c;
        var (r, g, b) = (int)h switch
        {
            0 => (c, x, 0d), 1 => (x, c, 0d), 2 => (0d, c, x), 3 => (0d, x, c), 4 => (x, 0d, c), _ => (c, 0d, x)
        };
        byte Channel(double v) => (byte)Math.Round((v + m) * 255);
        return Color.FromRgb(Channel(r), Channel(g), Channel(b));
    }

    internal static string Choose(Window owner, Color initial)
    {
        var picker = new ColourPickerDialog(owner, initial);
        if (picker.ShowDialog() != true) return null;
        return picker.accent ? "accent" : $"{picker.colour.R:X2}{picker.colour.G:X2}{picker.colour.B:X2}";
    }
}
