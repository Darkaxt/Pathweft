// LN-12, LN-14, LN-16 (docs/LENOVO.md), after Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// LenovoLegionToolkit.WPF/Windows/KeyboardBacklight/Spectrum/SpectrumKeyboardBacklightEditEffectWindow.xaml.cs.
// AMB-45 (docs/AMBILIGHT-PARITY.md): as many speeds and colours as a light has, and a colour for each LED.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer.Thermals;

/// Shared dialog for adding or editing a light effect on a per-key keyboard or Dynamic Lighting device.
internal sealed class LightEffectDialog : Window
{
    readonly LightEffectEditor editor;
    LightEffectChoice result;

    /// lights: the LEDs, for the kinds that give each its own colour.
    internal LightEffectDialog(Window owner, string title, LightEffectKind[] kinds, LightEffectChoice now, LightLeds lights = null) : this(owner, title, [new("", kinds, now, lights)]) { }

    /// said: why the last choice was refused.
    internal LightEffectDialog(Window owner, string title, LightEffectPart[] parts, int first = 0, string said = null)
    {
        Owner = owner; Title = title; Width = parts.Any(p => p.Kinds.Any(k => k.Leds > 0)) ? 460 : 400; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false; Background = Brushes.Transparent;
        SetResourceReference(ForegroundProperty, "Palette.E8EEF6");
        FontFamily = new("Segoe UI Variable Text, Segoe UI"); FontSize = 12;
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);

        editor = new LightEffectEditor(this, parts, first, said);
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var ok = new Button { Content = "Apply", IsDefault = true, Tag = "on", Margin = new(8, 0, 0, 0) };
        foreach (var b in new[] { cancel, ok }) b.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(cancel, "Cancel");
        AutomationProperties.SetName(ok, "Apply");
        ok.Click += (_, _) => { result = editor.BuildResult(); DialogResult = true; };

        var panel = new StackPanel { Margin = (Thickness)Application.Current.FindResource("AuxiliaryMargin"), Children = { editor, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 14, 0, 0), Children = { cancel, ok } } } };
        var root = new Grid { Background = MainWindow.Tint(), Children = { panel } };
        Content = root;
        AuxiliaryWindows.Prepare(this, root);
    }

    internal static LightEffectChoice Choose(Window owner, string title, LightEffectKind[] kinds, LightEffectChoice now, LightLeds lights = null)
    {
        var d = new LightEffectDialog(owner, title, kinds, now, lights);
        return d.ShowDialog() == true ? d.result : null;
    }

    /// Which part it was chosen for, and what.
    internal static (int Part, LightEffectChoice Choice)? Choose(Window owner, string title, LightEffectPart[] parts, int first, string said)
    {
        var d = new LightEffectDialog(owner, title, parts, first, said);
        return d.ShowDialog() == true ? (d.editor.SelectedPart, d.result) : null;
    }

#if DEBUG
    internal void SelectTypeForVerification(string id) => editor.SelectTypeForVerification(id);
    internal Func<string, string> ColourForVerification { get => editor.ColourForVerification; set => editor.ColourForVerification = value; }
    internal ComboBox PartsForVerification => editor.PartsForVerification;
    internal TextBox CountForVerification => editor.CountForVerification;
    internal (TextBox Speed, TextBox Level) TypedForVerification => editor.TypedForVerification;
    internal LightLedColours LedsForVerification => editor.LedsForVerification;
    internal Slider SpeedForVerification => editor.SpeedForVerification;
    internal Slider LevelSliderForVerification => editor.LevelSliderForVerification;
    internal bool LevelForVerification => editor.LevelForVerification;
    internal int SwatchesForVerification => editor.SwatchesForVerification;
    internal Button SwatchForVerification(int number) => editor.SwatchForVerification(number);
    internal (Button Earlier, Button Later, string Says) PagesForVerification => editor.PagesForVerification;
    internal LightEffectChoice ResultForVerification() => result = editor.BuildResult();
    internal (bool Speed, bool Direction, bool Colours, bool Random, bool Boost) VisibleForVerification => editor.VisibleForVerification;
#endif
}
