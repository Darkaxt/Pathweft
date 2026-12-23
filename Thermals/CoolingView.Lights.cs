using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer.Thermals;

// Ported from THRM frontend ControlPanel.tsx and components/control-panel/light-strip.ts (695dfb5).
internal sealed partial class CoolingView
{
    static readonly (string Name, string[] Colours)[] LightPalettes =
        [("Neon", ["FF0080", "00FFFF", "8000FF"]), ("Forest", ["56A954", "A1D26A", "2C7873"]), ("Glacier", ["50AAFF", "74D6FF", "C8F0FF"])];
    static readonly string[] BandPresets = ["Green flow (slow)", "Yellow flow (medium)", "Red flow (fast)", "Solid red", "White over blue"];
    static readonly string[] LightSpeeds = ["slow", "medium", "fast"];
    static readonly string[] DefaultSwatches = ["FF0000", "00FF00", "0080FF"];
    readonly StackPanel lightControls = new(), bandEditor = new(), bandRows = new();
    readonly WrapPanel swatchRow = new(), paletteRow = new();
    readonly TextBlock lightTemperature = new(), lightNote = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 6) };
    readonly LightStripPreview lightPreview = new();
    readonly ComboBox hysteresis = new();
    readonly Button applyLights = new() { Content = "Apply lights" }, discardLights = new() { Content = "Discard" },
        addBand = new() { Content = "Add band", HorizontalAlignment = HorizontalAlignment.Left };
    readonly List<string> lightColours = [];
    readonly List<LightBandRow> lightBands = [];
    CoolerConfigInfo loadedLights;
    bool lightsFilling, lightsDirty, lightsApplying;
    string draftLightSpeed = "medium";
    string DraftLightMode => (lights.SelectedItem as Choice)?.Id ?? "off";
    int SwatchLimit => DraftLightMode switch { "single" => 1, "multi" => 3, "rotation" => 6, "breathing" => 5, _ => 0 };
    int SwatchCount => Math.Min(SwatchLimit, Math.Max(DraftLightMode == "single" ? 1 : 3, lightColours.Count));
    sealed record LightBandRow(TextBox From, ComboBox Preset, TextBlock Range, Button Remove, Border Frame);

    void BuildLightEditor()
    {
        lower.Children.Add(lightControls);
        AutomationProperties.SetName(lightPreview, "Six LED light preview");
        lightControls.Children.Add(lightPreview);
        lightControls.Children.Add(swatchRow);
        foreach (var (name, colours) in LightPalettes)
            paletteRow.Children.Add(LightAction(name, () => UsePalette(colours)));
        lightControls.Children.Add(paletteRow);
        lightTemperature.Margin = new(0, 4, 0, 4);
        bandEditor.Children.Add(lightTemperature);
        bandEditor.Children.Add(bandRows);
        StyleLightAction(addBand);
        addBand.Click += (_, _) => AddBand();
        bandEditor.Children.Add(addBand);
        var choiceRow = new Grid { Margin = new(0, 4, 0, 4) };
        choiceRow.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        choiceRow.ColumnDefinitions.Add(new() { Width = new(160) });
        choiceRow.Children.Add(new TextBlock { Text = "Hysteresis", VerticalAlignment = VerticalAlignment.Center });
        hysteresis.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(hysteresis, "Light band hysteresis");
        hysteresis.ToolTip = "How far the temperature must move past a band boundary before the lights switch";
        for (int i = 0; i <= 10; i++) hysteresis.Items.Add($"{i} °C");
        hysteresis.SelectionChanged += (_, _) => EditLights();
        SetColumn(hysteresis, 1); choiceRow.Children.Add(hysteresis);
        bandEditor.Children.Add(choiceRow);
        lightControls.Children.Add(bandEditor);
        lightNote.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        lightControls.Children.Add(lightNote);
        var actions = new WrapPanel();
        foreach (var b in new[] { applyLights, discardLights }) { StyleLightAction(b); actions.Children.Add(b); }
        applyLights.Tag = "on";
        applyLights.Click += (_, _) => lightsAction = ApplyLights();
        discardLights.Click += (_, _) => DiscardLights();
        lightControls.Children.Add(actions);
    }

    static void StyleLightAction(Button b)
    {
        b.Margin = new(0, 0, 8, 6);
        b.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(b, (string)b.Content);
    }

    static Button LightAction(string name, Action action)
    {
        var b = new Button { Content = name };
        StyleLightAction(b);
        b.Click += (_, _) => action();
        return b;
    }

    void FillLights(CoolerConfigInfo cfg)
    {
        if (!lightsDirty && !lightsApplying && cfg != null && !SameLights(loadedLights, cfg)) LoadLights(cfg);
        UpdateLights();
    }

    static bool SameLights(CoolerConfigInfo a, CoolerConfigInfo b) => a != null && a.Lights == b.Lights && a.LightSpeed == b.LightSpeed
        && a.Brightness == b.Brightness && a.BandHysteresis == b.BandHysteresis && a.Colours.SequenceEqual(b.Colours) && a.Bands.SequenceEqual(b.Bands);

    void LoadLights(CoolerConfigInfo cfg)
    {
        lightsFilling = true;
        try
        {
            loadedLights = cfg;
            lights.SelectedItem = lights.Items.Cast<Choice>().FirstOrDefault(c => c.Id == cfg.Lights);
            brightness.Value = cfg.Brightness;
            brightnessText.Text = (int)brightness.Value + "%";
            draftLightSpeed = cfg.LightSpeed;
            lightColours.Clear(); lightColours.AddRange(cfg.Colours);
            bandRows.Children.Clear(); lightBands.Clear();
            foreach (var (min, preset) in cfg.Bands) BuildBand(min, preset);
            if (lightBands.Count == 0) BuildBand(0, 1);
            hysteresis.SelectedIndex = cfg.BandHysteresis;
            RenderSwatches();
        }
        finally { lightsFilling = false; }
    }

    void EditLights()
    {
        if (lightsFilling || !settingsPage || loadedLights == null) return;
        lightsDirty = true;
        if (lastSwatchMode != DraftLightMode) RenderSwatches();
        UpdateLights();
    }

    string lastSwatchMode, shownAccent;
    bool HasAccentSwatch => lightColours.Take(SwatchCount).Contains("accent");
    // Audit issue 170: One colour with no colour saved is white, as the service draws it (CoolerLights.Program).
    string SwatchHex(int index) => index < lightColours.Count ? lightColours[index]
        : DraftLightMode == "single" && index == 0 ? "FFFFFF"
        : index < DefaultSwatches.Length ? DefaultSwatches[index] : "000000";

    void RenderSwatches()
    {
        lastSwatchMode = DraftLightMode;
        shownAccent = HasAccentSwatch ? CoolerAccent.Read() : null;
        swatchRow.Children.Clear();
        for (int i = 0; i < SwatchCount; i++)
        {
            int index = i;
            string swatch = SwatchHex(i);
            string hex = CoolerAccent.Resolve(swatch, shownAccent);
            bool follows = swatch == "accent";
            var sample = new Border { Width = 24, Height = 16, CornerRadius = new(3), Background = new SolidColorBrush(LightStripPreview.Hex(hex)) };
            if (follows) sample.Child = new Border { Width = 7, Height = 7, CornerRadius = new(4), Background = Brushes.White,
                BorderBrush = Brushes.Black, BorderThickness = new(1), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
            var b = LightAction($"Colour {i + 1}" + (follows ? ": Windows accent colour" : ""), () =>
            {
                if (ColourPickerDialog.Choose(Window.GetWindow(this), LightStripPreview.Hex(hex)) is { } colour)
                {
                    while (lightColours.Count <= index) lightColours.Add(SwatchHex(lightColours.Count));
                    lightColours[index] = colour;
                    RenderSwatches(); EditLights();
                }
            });
            b.ToolTip = follows ? $"Colour {i + 1}: Windows accent colour" : $"Colour {i + 1}: #{hex}"; b.Content = sample;
            swatchRow.Children.Add(b);
        }
        if (SwatchCount < SwatchLimit)
            swatchRow.Children.Add(LightAction("Add colour", () =>
            {
                int count = SwatchCount;
                while (lightColours.Count <= count) lightColours.Add(SwatchHex(lightColours.Count));
                RenderSwatches(); EditLights();
            }));
        if (SwatchCount > 3)
            swatchRow.Children.Add(LightAction("Remove last colour", () =>
            {
                lightColours.RemoveRange(SwatchCount - 1, lightColours.Count - SwatchCount + 1);
                RenderSwatches(); EditLights();
            }));
    }

    void UsePalette(string[] colours)
    {
        lightColours.Clear(); lightColours.AddRange(colours);
        RenderSwatches(); EditLights();
    }

    void BuildBand(int min, int preset)
    {
        int index = lightBands.Count;
        var from = new TextBox { Text = min.ToString(CultureInfo.InvariantCulture), IsReadOnly = index == 0, MaxLength = 3,
            Width = 46, Margin = new(0, 0, 6, 4), VerticalContentAlignment = VerticalAlignment.Center }.Styled(narrow: true);
        var pick = new ComboBox { Width = 160, Margin = new(0, 0, 6, 4) };
        pick.SetResourceReference(StyleProperty, "PreviewClipCombo");
        for (int i = 0; i < BandPresets.Length; i++) pick.Items.Add($"{i + 1} · {BandPresets[i]}");
        pick.SelectedIndex = Math.Clamp(preset, 1, 5) - 1;
        var range = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 6, 4) };
        var panel = new WrapPanel { Children = { new TextBlock { Text = "From", Margin = new(0, 0, 6, 4), VerticalAlignment = VerticalAlignment.Center },
            from, new TextBlock { Text = "°C", Margin = new(0, 0, 8, 4), VerticalAlignment = VerticalAlignment.Center }, pick, range } };
        var frame = new Border { BorderThickness = new(2, 0, 0, 0), Padding = new(6, 2, 0, 0), Child = panel };
        var remove = LightAction("Remove", () =>
        {
            lightBands.RemoveAll(row => row.Frame == frame);
            bandRows.Children.Remove(frame); EditLights();
        });
        panel.Children.Add(remove);
        lightBands.Add(new(from, pick, range, remove, frame)); bandRows.Children.Add(frame);
        from.TextChanged += (_, _) => EditLights();
        pick.SelectionChanged += (_, _) => EditLights();
    }

    (int MinTemp, int Preset)[] ReadBands()
    {
        var rows = new (int, int)[lightBands.Count];
        int previous = -1;
        for (int i = 0; i < rows.Length; i++)
        {
            var row = lightBands[i];
            if (!int.TryParse(row.From.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int min) || min <= previous || min > 110 || i == 0 && min != 0)
                return null;
            rows[i] = (min, row.Preset.SelectedIndex + 1); previous = min;
        }
        return rows;
    }

    void AddBand()
    {
        var bands = ReadBands();
        if (bands is not { Length: > 0 and < 5 } || bands[^1].MinTemp == 110) return;
        BuildBand(Math.Min(110, bands[^1].MinTemp + 5), bands[^1].Preset);
        EditLights();
    }

    void UpdateLights()
    {
        var bands = ReadBands();
        bool smart = DraftLightMode == "smart_temp", animated = DraftLightMode is "rotation" or "flow" or "breathing";
        speedPill.Visibility = animated ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < speedButtons.Length; i++) speedButtons[i].Tag = LightSpeeds[i] == draftLightSpeed ? "on" : null;
        brightness.Visibility = brightnessText.Visibility = DraftLightMode is "off" or "smart_temp" ? Visibility.Collapsed : Visibility.Visible;
        swatchRow.Visibility = paletteRow.Visibility = SwatchLimit > 0 ? Visibility.Visible : Visibility.Collapsed;
        bandEditor.Visibility = smart ? Visibility.Visible : Visibility.Collapsed;
        int? temp = info?.LightTemp;
        int active = -1;
        if (smart && bands is { Length: > 0 })
        {
            if (info?.Config is { Lights: "smart_temp" } saved && bands.SequenceEqual(saved.Bands) && info.LightBand is int index && index >= 0 && index < bands.Length)
                active = index;
            else if (temp is int live) active = Array.FindLastIndex(bands, x => x.MinTemp <= live);
        }
        lightTemperature.Text = temp is int t ? $"Now {t} °C" : "No temperature reading";
        for (int i = 0; i < lightBands.Count; i++)
        {
            var row = lightBands[i];
            AutomationProperties.SetName(row.From, $"Band {i + 1} starts at (°C)");
            AutomationProperties.SetName(row.Preset, $"Band {i + 1} preset");
            AutomationProperties.SetName(row.Remove, $"Remove band {i + 1}");
            row.Range.Text = bands == null ? "" : (i + 1 < bands.Length ? $"{bands[i].MinTemp}–{bands[i + 1].MinTemp - 1} °C" : $"{bands[i].MinTemp} °C and above") + (active == i ? " · Active" : "");
            row.Remove.Visibility = i == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (active == i) row.Frame.SetResourceReference(Border.BorderBrushProperty, "Accent");
            else row.Frame.ClearValue(Border.BorderBrushProperty);
        }
        addBand.IsEnabled = bands is { Length: > 0 and < 5 } && bands[^1].MinTemp < 110;
        applyLights.IsEnabled = !lightsApplying && lightsDirty && bands is { Length: > 0 };
        discardLights.IsEnabled = !lightsApplying && lightsDirty;
        lightControls.IsEnabled = !lightsApplying;
        lightNote.Text = lightsApplying ? "Applying lights…"
            : info?.Config == null && lightsDirty ? "Light changes may not be saved. Apply again when the hardware service answers."
            : bands == null ? "Use increasing band temperatures from 0 to 110 °C."
            : lightsDirty ? "Light changes are not saved yet (or the save was not confirmed). Select Apply lights to save them."
            : info?.Config is { UsesAccent: true, AccentRgb: null } ? "Waiting for the Windows accent colour to settle."
            : lightApplySaved ? "Saved; it applies while Pathweft controls a connected cooler." : "";
        if (HasAccentSwatch && shownAccent != CoolerAccent.Read()) RenderSwatches();
        lightPreview.Set(DraftLightMode, draftLightSpeed, (int)brightness.Value,
            Enumerable.Range(0, SwatchCount).Select(i => CoolerAccent.Resolve(SwatchHex(i), shownAccent)).ToArray(), bands is { Length: > 0 } ? bands[Math.Max(0, active)].Preset : 1);
    }

    bool lightApplySaved;
    Task lightsAction = Task.CompletedTask;
    async Task ApplyLights()
    {
        if (!applyLights.IsEnabled || ReadBands() is not { } bands) return;
        lightApplySaved = false;
        lightsApplying = true;
        UpdateLights();
        try
        {
            var patch = new { lights = DraftLightMode, light_speed = draftLightSpeed, brightness = (int)brightness.Value,
                colours = SwatchCount > 0 ? Enumerable.Range(0, SwatchCount).Select(SwatchHex).ToArray()
                    : lightColours.Count == 0 ? DefaultSwatches : lightColours.ToArray(),
                bands = bands.Select(b => new[] { b.MinTemp, b.Preset }).ToArray(), band_hysteresis = hysteresis.SelectedIndex };
#if DEBUG
            lightRequestsForVerification++;
#endif
            CoolerAnswer reply = null;
            if (await Ask(async () => reply = await CoolerClient.SetAsync(patch, CancellationToken.None)))
            {
                lightsDirty = false;
                lightApplySaved = reply.Outcome == "saved";
                if (reply.Config != null) LoadLights(reply.Config);
                shownConfig = null;
                await RefreshAsync();
            }
        }
        finally { lightsApplying = false; UpdateLights(); }
    }

    void DiscardLights()
    {
        if (lightsApplying || info?.Config is not { } cfg) return;
        lightsDirty = false;
        LoadLights(cfg); UpdateLights();
    }

#if DEBUG
    int lightRequestsForVerification;
    internal int LightRequestsForVerification => lightRequestsForVerification;
    internal ComboBox LightModeForVerification => lights;
    internal void LoadEmptyPaletteForVerification() => LoadLights(loadedLights with { Colours = [] });
    internal ComboBox HysteresisForVerification => hysteresis;
    internal Button AddBandForVerification => addBand;
    internal Button RemoveBandForVerification(int index) => lightBands[index].Remove;
    internal TextBox LightBandFromForVerification(int index) => lightBands[index].From;
    internal (int MinTemp, int Preset)[] LightBandsForVerification => ReadBands();
    internal string[] LightColoursForVerification => lightColours.ToArray();
    internal Button PaletteForVerification(int index) => (Button)paletteRow.Children[index];
    internal Button DiscardLightsForVerification => discardLights;
    internal Task ApplyLightsForVerification()
    {
        applyLights.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return lightsAction;
    }
#endif
}
