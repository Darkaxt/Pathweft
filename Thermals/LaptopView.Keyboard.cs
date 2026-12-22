// LN-06, LN-12, LN-15 (docs/LENOVO.md): the Keyboard backlight controls in Settings, Laptop.
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer.Thermals;

internal sealed partial class LaptopView
{
    Slider keyLevel;
    ComboBox keyProfile, zoneEffect, zoneSpeed, zoneBrightness;
    CheckBox keyLogo;
    Button[] zonePresets = [];
    Button[] zoneColours = [];
    StackPanel zoneDetails;
    Button zoneSameColour, zoneImport;

    static readonly Choice[] ZoneEffects =
    [
        new("static", "Static"), new("breathing", "Breathing"), new("wave_left", "Wave left"), new("wave_right", "Wave right"), new("smooth", "Smooth"),
    ];

    void BuildKeyboard()
    {
        keyboardPanel.Children.Clear();
        (keyLevel, keyProfile, zoneEffect, zoneSpeed, zoneBrightness, keyLogo, zonePresets, zoneColours, zoneDetails, zoneSameColour, zoneImport)
            = (null, null, null, null, null, null, [], [], null, null, null);
        if (info.Keyboard is not { } k) return;
        void Lights(object fields) => _ = Send(new { keyboard = fields });
        switch (k.Kind)
        {
            case "keys" or "white":
                int top = k.Kind == "keys" ? 9 : k.Levels;
                keyLevel = new Slider { Minimum = 0, Maximum = top, TickFrequency = 1, IsSnapToTickEnabled = true, Width = 150, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(keyLevel, "Keyboard backlight");
                keyLevel.ValueChanged += (_, _) => { if (!filling) Later("keylevel", () => Lights(k.Kind == "keys" ? (object)new { brightness = (int)keyLevel.Value } : new { level = (int)keyLevel.Value })); };
                keyboardPanel.Children.Add(Row("Backlight", keyLevel, "Off at the left"));
                controls["keyboard"] = keyLevel;
                if (k.Kind == "white") return;
                keyProfile = Combo("Keyboard light profile");
                for (int n = 1; n <= 6; n++) keyProfile.Items.Add(new Choice(n.ToString(CultureInfo.InvariantCulture), "Profile " + n));
                Picked(keyProfile, id => Lights(new { profile = int.Parse(id, CultureInfo.InvariantCulture) }));
                keyboardPanel.Children.Add(Row("Light profile", keyProfile));
                keyLogo = new CheckBox { Content = "Lid logo", Margin = new(0, 3, 0, 5) };
                AutomationProperties.SetName(keyLogo, "Lid logo light");
                keyLogo.Click += (_, _) => Lights(new { logo = keyLogo.IsChecked == true });
                if (k.Logo != null && info.Feature("logo_light") == null) keyboardPanel.Children.Add(keyLogo);
                var actions = new WrapPanel { Margin = new(0, 2, 0, 0) };
                var edit = new Button { Content = "Edit effects", Margin = new(0, 0, 6, 0) };
                edit.SetResourceReference(StyleProperty, "AuxiliaryAction");
                AutomationProperties.SetName(edit, "Edit effects");
                edit.Click += (_, _) =>
                {
                    if (info?.Keyboard is not { Kind: "keys" } now) return;
                    var w = new KeyboardLightsWindow(Window.GetWindow(this), now.Profile, now.Brightness);
                    w.ShowDialog();
                    _ = RefreshAsync();
                };
                controls["edit_effects"] = edit;
                actions.Children.Add(edit);
                var reset = new Button { Content = "Reset this profile", ToolTip = "Puts the factory effects back in the profile shown" };
                reset.SetResourceReference(StyleProperty, "AuxiliaryAction");
                AutomationProperties.SetName(reset, "Reset this profile");
                reset.Click += (_, _) =>
                {
                    if (info?.Keyboard is { } now && Choose($"Reset keyboard light profile {now.Profile}?", "Its effects are replaced by the factory ones.", "Reset", "Cancel") == 0) Lights(new { reset_profile = now.Profile });
                };
                controls["reset_profile"] = reset;
                actions.Children.Add(reset);
                keyboardPanel.Children.Add(actions);
                return;

            case "zones":
                var presetBar = new WrapPanel { Margin = new(0, 2, 0, 6) };
                zonePresets = Enumerable.Range(0, 5).Select(p =>
                {
                    string label = p == 0 ? "Off" : "Preset " + p;
                    var b = new Button { Content = label, FontSize = 12, Padding = new(10, 4, 10, 4) };
                    b.SetResourceReference(StyleProperty, "Tab");
                    AutomationProperties.SetName(b, "Keyboard preset: " + label);
                    b.Click += (_, _) => Lights(new { preset = p });
                    presetBar.Children.Add(b);
                    return b;
                }).ToArray();
                keyboardPanel.Children.Add(Row("Preset", presetBar));
                controls["keyboard"] = zonePresets[0];

                zoneDetails = new StackPanel();
                zoneEffect = Combo("Keyboard light effect"); zoneSpeed = Combo("Effect speed"); zoneBrightness = Combo("Keyboard brightness");
                foreach (var e in ZoneEffects) zoneEffect.Items.Add(e);
                for (int n = 1; n <= 4; n++) zoneSpeed.Items.Add(new Choice(n.ToString(CultureInfo.InvariantCulture), n switch { 1 => "Slowest", 2 => "Slow", 3 => "Fast", _ => "Fastest" }));
                zoneBrightness.Items.Add(new Choice("1", "Low")); zoneBrightness.Items.Add(new Choice("2", "High"));
                Picked(zoneEffect, id => Lights(new { effect = id }));
                Picked(zoneSpeed, id => Lights(new { speed = int.Parse(id, CultureInfo.InvariantCulture) }));
                Picked(zoneBrightness, id => Lights(new { brightness = int.Parse(id, CultureInfo.InvariantCulture) }));
                zoneDetails.Children.Add(Row("Effect", zoneEffect));
                zoneDetails.Children.Add(Row("Speed", zoneSpeed));
                zoneDetails.Children.Add(Row("Brightness", zoneBrightness));
                controls["zone_effect"] = zoneEffect;
                controls["zone_speed"] = zoneSpeed;
                controls["zone_brightness"] = zoneBrightness;

                var colours = new StackPanel { Orientation = Orientation.Horizontal };
                zoneColours = Enumerable.Range(0, 4).Select(i =>
                {
                    var b = new Button { Width = 34, Height = 26, Margin = new(4, 0, 0, 0), ToolTip = "Zone " + (i + 1) };
                    AutomationProperties.SetName(b, $"Colour of zone {i + 1}");
                    b.Click += (_, _) => PickZone(i);
                    colours.Children.Add(b);
                    return b;
                }).ToArray();
                zoneSameColour = new Button { Content = "Same colour", Margin = new(8, 0, 0, 0), ToolTip = "Copies the first zone's colour to the other three" };
                zoneSameColour.SetResourceReference(StyleProperty, "AuxiliaryAction");
                AutomationProperties.SetName(zoneSameColour, "Same colour");
                zoneSameColour.Click += (_, _) => Lights(new { same_colour = true });
                colours.Children.Add(zoneSameColour);
                controls["zone_same_colour"] = zoneSameColour;
                zoneDetails.Children.Add(Row("Colours", colours, "The keyboard's four zones, from the left"));
                keyboardPanel.Children.Add(zoneDetails);

                zoneImport = new Button { Content = "Import from Lenovo Legion Toolkit", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 0, 0) };
                zoneImport.SetResourceReference(StyleProperty, "AuxiliaryAction");
                AutomationProperties.SetName(zoneImport, "Import from Lenovo Legion Toolkit");
                zoneImport.Click += (_, _) => ImportToolkitZones();
                controls["zone_import"] = zoneImport;
                keyboardPanel.Children.Add(zoneImport);
                return;
        }
    }

    void ImportToolkitZones()
    {
        string path = LaptopClient.ToolkitRgbKeyboard;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) { Say("Lenovo Legion Toolkit's keyboard presets file was not found.", "RiskHigh"); return; }
        try
        {
            string text = File.ReadAllText(path);
            _ = Send(new { keyboard = new { import = text } });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(ex.Message, "RiskHigh"); }
    }

    void PickZone(int zone)
    {
        var now = info?.Keyboard?.Zones ?? LaptopZonesInfo.Default;
        string picked = ColourPickerDialog.Choose(Window.GetWindow(this), LightStripPreview.Hex(now.Colours[zone]));
        if (picked == null) return;
        if (picked == "accent" && TryFindResource("Accent") is SolidColorBrush a) picked = $"{a.Color.R:X2}{a.Color.G:X2}{a.Color.B:X2}";
        SetZone(zone, picked);
    }

    internal void SetZone(int zone, string colour)
    {
        var colours = (info?.Keyboard?.Zones ?? LaptopZonesInfo.Default).Colours.ToArray();
        colours[zone] = colour;
        _ = Send(new { keyboard = new { colours } });
    }

    void ShowKeyboard()
    {
        if (info.Keyboard is not { } k) return;
        if (keyLevel != null && !keyLevel.IsMouseCaptureWithin && !later.ContainsKey("keylevel")) keyLevel.Value = k.Kind == "keys" ? k.Brightness : k.Level;
        if (keyProfile != null) keyProfile.SelectedItem = keyProfile.Items.Cast<Choice>().FirstOrDefault(c => c.Id == k.Profile.ToString(CultureInfo.InvariantCulture));
        if (keyLogo != null) keyLogo.IsChecked = k.Logo == true;
        if (zonePresets.Length == 0) return;

        int active = Math.Clamp(k.Active, 0, 4);
        for (int i = 0; i < zonePresets.Length; i++) zonePresets[i].Tag = i == active ? "on" : null;
        if (zoneImport != null)
            zoneImport.Visibility = !string.IsNullOrEmpty(LaptopClient.ToolkitRgbKeyboard) && File.Exists(LaptopClient.ToolkitRgbKeyboard) ? Visibility.Visible : Visibility.Collapsed;

        bool off = active == 0;
        zoneDetails.Visibility = off ? Visibility.Collapsed : Visibility.Visible;
        if (off) return;

        var z = k.Zones ?? (k.Presets is { Length: >= 4 } ? k.Presets[active - 1] : null) ?? LaptopZonesInfo.Default;
        zoneEffect.SelectedItem = ZoneEffects.FirstOrDefault(e => e.Id == z.Effect) ?? ZoneEffects[0];
        zoneSpeed.SelectedIndex = Math.Clamp(z.Speed, 1, 4) - 1;
        zoneBrightness.SelectedIndex = Math.Clamp(z.Brightness, 1, 2) - 1;
        ((Grid)zoneSpeed.Parent).Visibility = z.Effect == "static" ? Visibility.Collapsed : Visibility.Visible;
        ((Grid)((FrameworkElement)zoneColours[0].Parent).Parent).Visibility = z.Effect is "static" or "breathing" ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < 4; i++)
            zoneColours[i].Background = new SolidColorBrush(LightStripPreview.Hex(i < z.Colours.Length ? z.Colours[i] : "FFFFFF"));
    }

#if DEBUG
    internal Button ZonePresetForVerification(int preset) => zonePresets[preset];
#endif
}
