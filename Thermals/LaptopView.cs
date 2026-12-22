using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer.Thermals;

// LN-08 (docs/LENOVO.md): Settings, Laptop. It reads laptop_status every 2 seconds while shown and sends each change
// once; the controls shown are the ones the laptop has. The Custom preset card is in LaptopView.Preset.cs.
internal sealed partial class LaptopView : ContentControl
{
    internal sealed record Choice(string Id, string Name);

    readonly StackPanel page = new();
    readonly Button[] modeButtons;
    readonly CheckBox onBattery = new() { Content = "Allow on battery", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 4, 0, 4), ToolTip = "Performance, Extreme and Custom also on battery; the battery may not supply the power they ask for" };
    readonly WrapPanel chips = new() { Margin = new(0, 2, 0, 6) }, result = new() { Margin = new(0, 0, 0, 4) };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    // Power source card
    readonly CheckBox sourceRule = new() { Content = "Change the mode with the power source", Margin = new(0, 3, 0, 5) }, windowsMode = new() { Content = "Windows' power mode follows the laptop's", Margin = new(0, 3, 0, 5) };
    readonly ComboBox adapterMode = Combo("Mode on the power adapter"), batteryMode = Combo("Mode on battery");
    readonly StackPanel sourceRows = new() { Margin = new(0, 4, 0, 6) }, windowsRows = new() { Margin = new(0, 4, 0, 0) };
    readonly Dictionary<string, ComboBox> windowsChoices = [];
    // Switches and the keyboard backlight, built from what the laptop has
    readonly StackPanel groups = new();
    readonly Dictionary<string, FrameworkElement> controls = [];
    readonly StackPanel keyboardPanel = new();
    Button fnHoldButton;
    MenuItem[] fnHoldItems = [];
    string builtShape;
    LaptopInfo info;
    bool busy, filling;
    int sending;

#if DEBUG
    internal Func<string, string[], int> ChooseForVerification;
    internal Func<string, string, string> AskForVerification;
    internal int RestartsForVerification;
    internal LaptopInfo InfoForVerification => info;
    internal FrameworkElement ControlForVerification(string id) => controls.GetValueOrDefault(id);
    internal Button ModeForVerification(string id) => modeButtons[Array.FindIndex(LaptopClient.Modes, m => m.Id == id)];
    internal string[] ChipsForVerification => chips.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text).ToArray();
    internal string ResultForVerification => string.Join("; ", result.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text));
#endif

    internal LaptopView()
    {
        Focusable = false;
        Content = page;
        AutomationProperties.SetName(this, "Laptop");
        var bar = new WrapPanel();
        modeButtons = LaptopClient.Modes.Select(m =>
        {
            var b = new Button { Content = m.Name, FontSize = 12, Padding = new(10, 4, 10, 4) };
            b.SetResourceReference(StyleProperty, "Tab"); // the choice buttons of Settings, Appearance
            AutomationProperties.SetName(b, "Power mode: " + m.Name);
            b.Click += (_, _) => _ = Send(new { mode = m.Id });
            return b;
        }).ToArray();
        foreach (var b in modeButtons) bar.Children.Add(b);
        Switched(onBattery, "allow_on_battery");
        page.Children.Add(Section("Power mode", new StackPanel { Children = { bar, onBattery } }));
        AutomationProperties.SetName(chips, "Laptop state"); page.Children.Add(chips);
        AutomationProperties.SetName(result, "Laptop change result"); page.Children.Add(result);
        BuildPreset();
        BuildSource();
        page.Children.Add(groups);
        SetResourceReference(ForegroundProperty, "Palette.E8EEF6");
        timer.Tick += (_, _) => _ = RefreshAsync();
        IsVisibleChanged += (_, _) => { if (IsVisible) { timer.Start(); _ = RefreshAsync(); } else timer.Stop(); };
    }

    static ComboBox Combo(string name)
    {
        var c = new ComboBox { DisplayMemberPath = "Name", Width = 160 };
        c.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(c, name);
        return c;
    }

    static StackPanel Section(string heading, UIElement content)
    {
        var section = new StackPanel { Margin = new(0, 0, 0, 10) };
        section.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, Margin = new(0, 6, 0, 6) });
        section.Children.Add(content);
        AutomationProperties.SetName(section, heading);
        return section;
    }

    static Grid Row(string label, FrameworkElement control, string tip = null)
    {
        var row = new Grid { Margin = new(0, 2, 0, 4), ToolTip = tip };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) });
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    void Switched(CheckBox box, string field)
    {
        AutomationProperties.SetName(box, (string)box.Content);
        box.Click += (_, _) => _ = Send(new Dictionary<string, object> { [field] = box.IsChecked == true });
    }

    void Picked(ComboBox combo, Action<string> chosen) =>
        combo.SelectionChanged += (_, _) => { if (!filling && combo.SelectedItem is Choice c) chosen(c.Id); };

    static void Fill(ComboBox combo, IEnumerable<Choice> choices, string selected)
    {
        var wanted = choices.ToArray();
        if (!combo.Items.Cast<Choice>().SequenceEqual(wanted)) { combo.Items.Clear(); foreach (var c in wanted) combo.Items.Add(c); }
        combo.SelectedItem = wanted.FirstOrDefault(c => c.Id == selected);
    }

    // --- LN-04 ---

    void BuildSource()
    {
        var panel = new StackPanel();
        sourceRule.ToolTip = "Sets the chosen mode when the power adapter is plugged in or unplugged; a mode you pick by hand stays until then";
        Switched(sourceRule, "source_rule");
        panel.Children.Add(sourceRule);
        Picked(adapterMode, id => _ = Send(new { adapter_mode = id }));
        Picked(batteryMode, id => _ = Send(new { battery_mode = id }));
        sourceRows.Children.Add(Row("On the power adapter", adapterMode));
        sourceRows.Children.Add(Row("On battery", batteryMode));
        panel.Children.Add(sourceRows);
        windowsMode.ToolTip = "Windows' power mode (Settings, System, Power) is set with each laptop mode; battery saver is left alone";
        Switched(windowsMode, "windows_mode");
        panel.Children.Add(windowsMode);
        foreach (var m in LaptopClient.Modes)
        {
            var combo = Combo("Windows' power mode in " + m.Name);
            Picked(combo, id => _ = Send(new { windows = new Dictionary<string, string> { [m.Id] = id } }));
            windowsChoices[m.Id] = combo;
            windowsRows.Children.Add(Row(m.Name, combo));
        }
        panel.Children.Add(windowsRows);
        page.Children.Add(Section("Power source", panel));
    }

    static readonly Choice[] WindowsModes = [new("efficiency", "Best power efficiency"), new("balanced", "Balanced"), new("performance", "Best performance")];

    void ShowSource(LaptopConfigInfo c)
    {
        sourceRule.IsChecked = c.SourceRule; windowsMode.IsChecked = c.WindowsMode;
        sourceRows.Visibility = c.SourceRule ? Visibility.Visible : Visibility.Collapsed;
        windowsRows.Visibility = c.WindowsMode ? Visibility.Visible : Visibility.Collapsed;
        var modes = info.Modes.Select(m => new Choice(m, LaptopClient.ModeName(m))).Prepend(new("none", "No change")).ToArray();
        Fill(adapterMode, modes, c.AdapterMode ?? "none");
        Fill(batteryMode, modes, c.BatteryMode ?? "none");
        foreach (var (id, combo) in windowsChoices)
        {
            ((Grid)combo.Parent).Visibility = info.Modes.Contains(id) ? Visibility.Visible : Visibility.Collapsed;
            Fill(combo, WindowsModes, c.Windows.GetValueOrDefault(id));
        }
    }

    // --- LN-05, LN-06, LN-07: the groups ---

    /// Builds the groups again only when what the laptop has changes, so a poll never takes the focus or closes a list.
    void BuildGroups()
    {
        string shape = string.Join("|", info.Features.Select(f => f.Id + ":" + string.Join(",", f.States))) + "#" + info.Keyboard?.Kind + info.Keyboard?.Levels + "#" + info.PrecisionTouchpad + "#" + info.PresetsSupported;
        if (shape == builtShape) return;
        builtShape = shape;
        groups.Children.Clear(); controls.Clear();
        foreach (string group in new[] { "Battery", "Keyboard", "Display and graphics", "Lights" })
        {
            var rows = new StackPanel();
            foreach (var s in LaptopClient.Switches.Where(s => s.Group == group))
                if (info.Feature(s.Id) is { } f)
                {
                    rows.Children.Add(SwitchRow(s, f));
                    if (s.Id == "fn_lock") rows.Children.Add(BuildFnHoldRow());
                }
            if (group == "Keyboard")
            {
                if (info.PrecisionTouchpad && DisplayActions.TouchpadLocked() != null)
                {
                    var box = new CheckBox { Content = "Lock the touchpad", Margin = new(0, 3, 0, 5), ToolTip = LaptopClient.Of("touchpad_lock").Tip };
                    AutomationProperties.SetName(box, "Lock the touchpad");
                    box.Click += (_, _) => DisplayActions.ToggleTouchpad();
                    controls["precision_touchpad"] = box;
                    rows.Children.Add(box);
                }
                BuildKeyboard();
                if (keyboardPanel.Children.Count > 0) { (keyboardPanel.Parent as Panel)?.Children.Remove(keyboardPanel); rows.Children.Add(keyboardPanel); }
            }
            if (group == "Display and graphics") BuildDisplay(rows);
            if (rows.Children.Count > 0) groups.Children.Add(Section(group, rows));
        }
    }

    FrameworkElement BuildFnHoldRow()
    {
        var menu = new ContextMenu();
        var choices = new[] { ("ctrl", "Ctrl"), ("shift", "Shift"), ("alt", "Alt") };
        fnHoldItems = choices.Select(c =>
        {
            var item = new MenuItem { Header = c.Item2, Tag = c.Item1, IsCheckable = true, StaysOpenOnClick = true };
            item.Click += (_, _) => _ = SendFnHold();
            menu.Items.Add(item);
            return item;
        }).ToArray();
        fnHoldButton = new Button { Content = "Off", Width = 160, HorizontalContentAlignment = HorizontalAlignment.Left };
        fnHoldButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(fnHoldButton, "Release while held");
        fnHoldButton.Click += (_, _) => { menu.PlacementTarget = fnHoldButton; menu.IsOpen = true; };
        controls["fn_hold"] = fnHoldButton;
        return Row("Release while held", fnHoldButton, "Temporarily turns Fn lock off while a chosen modifier key is held so it works with F1 to F12");
    }

    async Task SendFnHold()
    {
        // The helper listens to the keys, so this is its setting, not the service's.
        ThermalsSettings.Set(ThermalsSettings.FnHoldKey, string.Join(",", fnHoldItems.Where(i => i.IsChecked).Select(i => (string)i.Tag)));
        ShowFnHold();
        // A helper with the Start menu or Win+E has its key hook already and sees the file change.
        if (Settings.Profile != null || Settings.OwnStartMenu || Settings.TakeWinE) return;
        try { await Agent.ApplyAsync(Environment.ProcessPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or System.ComponentModel.Win32Exception) { Say(ex.Message, "RiskHigh"); }
    }

    void ShowFnHold()
    {
        if (fnHoldButton == null) return;
        string[] hold = ThermalsSettings.Read().FnHold.Split(',');
        foreach (var item in fnHoldItems) item.IsChecked = hold.Contains((string)item.Tag, StringComparer.OrdinalIgnoreCase);
        var names = fnHoldItems.Where(i => i.IsChecked).Select(i => (string)i.Header).ToArray();
        fnHoldButton.Content = names.Length == 0 ? "Off" : string.Join(", ", names);
    }

    FrameworkElement SwitchRow(LaptopClient.Switch s, LaptopFeatureInfo f)
    {
        if (f.States.Length == 2 && f.States.Contains("on"))
        {
            var box = new CheckBox { Content = s.Name, Margin = new(0, 3, 0, 5), ToolTip = s.Tip };
            AutomationProperties.SetName(box, s.Name);
            box.Click += (_, _) => _ = Send(new { feature = s.Id, value = box.IsChecked == true ? "on" : "off" });
            controls[s.Id] = box;
            return box;
        }
        var combo = Combo(s.Name);
        foreach (string state in f.States) combo.Items.Add(new Choice(state, LaptopClient.StateName(s.Id, state)));
        Picked(combo, id => _ = Send(new { feature = s.Id, value = id }));
        controls[s.Id] = combo;
        return Row(s.Name, combo, s.Tip);
    }

    void BuildDisplay(StackPanel rows)
    {
        if (DisplayActions.Rates() is { Rates.Length: > 1 } rates)
        {
            var combo = Combo("Refresh rate");
            foreach (int rate in rates.Rates) combo.Items.Add(new Choice(rate.ToString(CultureInfo.InvariantCulture), rate + " Hz"));
            Picked(combo, id => { if (DisplayActions.SetRate(int.Parse(id, CultureInfo.InvariantCulture)) is string error) Say(error, "RiskHigh"); else Say("Applied", "NetworkAllowed"); });
            controls["refresh_rate"] = combo;
            rows.Children.Add(Row("Refresh rate", combo, "The built-in display"));
        }
        var off = new Button { Content = "Turn off displays", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 0, 0), ToolTip = "Every display goes dark until you move the mouse or press a key" };
        off.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(off, "Turn off displays");
        // After the click ends, so letting the mouse button go does not turn them on again.
        off.Click += async (_, _) => { await Task.Delay(500); DisplayActions.TurnOff(); };
        controls["displays_off"] = off;
        rows.Children.Add(off);
    }

    // --- LN-06 ---

    Slider keyLevel;
    ComboBox keyProfile, zoneEffect, zoneSpeed, zoneBrightness;
    CheckBox keyLogo;
    Button[] zoneColours = [];

    static readonly Choice[] Effects = [new("off", "Off"), new("static", "Static"), new("breathing", "Breathing"), new("wave_left", "Wave left"), new("wave_right", "Wave right"), new("smooth", "Smooth")];

    void BuildKeyboard()
    {
        keyboardPanel.Children.Clear();
        (keyLevel, keyProfile, zoneEffect, zoneSpeed, zoneBrightness, keyLogo, zoneColours) = (null, null, null, null, null, null, []);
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
                var reset = new Button { Content = "Reset this profile", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 2, 0, 0), ToolTip = "Puts the factory effects back in the profile shown" };
                reset.SetResourceReference(StyleProperty, "AuxiliaryAction");
                AutomationProperties.SetName(reset, "Reset this profile");
                reset.Click += (_, _) =>
                {
                    if (info?.Keyboard is { } now && Choose($"Reset keyboard light profile {now.Profile}?", "Its effects are replaced by the factory ones.", "Reset", "Cancel") == 0) Lights(new { reset_profile = now.Profile });
                };
                controls["reset_profile"] = reset;
                keyboardPanel.Children.Add(reset);
                return;
            case "zones":
                zoneEffect = Combo("Keyboard light effect"); zoneSpeed = Combo("Effect speed"); zoneBrightness = Combo("Keyboard brightness");
                foreach (var e in Effects) zoneEffect.Items.Add(e);
                for (int n = 1; n <= 4; n++) zoneSpeed.Items.Add(new Choice(n.ToString(CultureInfo.InvariantCulture), n switch { 1 => "Slowest", 2 => "Slow", 3 => "Fast", _ => "Fastest" }));
                zoneBrightness.Items.Add(new Choice("1", "Low")); zoneBrightness.Items.Add(new Choice("2", "High"));
                Picked(zoneEffect, id => Lights(new { effect = id }));
                Picked(zoneSpeed, id => Lights(new { speed = int.Parse(id, CultureInfo.InvariantCulture) }));
                Picked(zoneBrightness, id => Lights(new { brightness = int.Parse(id, CultureInfo.InvariantCulture) }));
                keyboardPanel.Children.Add(Row("Backlight", zoneEffect)); keyboardPanel.Children.Add(Row("Speed", zoneSpeed)); keyboardPanel.Children.Add(Row("Brightness", zoneBrightness));
                var colours = new StackPanel { Orientation = Orientation.Horizontal };
                zoneColours = Enumerable.Range(0, 4).Select(i =>
                {
                    var b = new Button { Width = 34, Height = 26, Margin = new(4, 0, 0, 0), ToolTip = "Zone " + (i + 1) };
                    AutomationProperties.SetName(b, $"Colour of zone {i + 1}");
                    b.Click += (_, _) => PickZone(i);
                    colours.Children.Add(b);
                    return b;
                }).ToArray();
                keyboardPanel.Children.Add(Row("Colours", colours, "The keyboard's four zones, from the left"));
                controls["keyboard"] = zoneEffect;
                return;
        }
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
        if (zoneEffect == null) return;
        var z = k.Zones;
        zoneEffect.SelectedItem = z == null ? null : Effects.FirstOrDefault(e => e.Id == z.Effect);
        z ??= LaptopZonesInfo.Default;
        zoneSpeed.SelectedIndex = Math.Clamp(z.Speed, 1, 4) - 1; zoneBrightness.SelectedIndex = Math.Clamp(z.Brightness, 1, 2) - 1;
        ((Grid)zoneSpeed.Parent).Visibility = z.Effect is "off" or "static" ? Visibility.Collapsed : Visibility.Visible;
        ((Grid)zoneBrightness.Parent).Visibility = z.Effect == "off" ? Visibility.Collapsed : Visibility.Visible;
        ((Grid)((FrameworkElement)zoneColours[0].Parent).Parent).Visibility = z.Effect is "static" or "breathing" ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < 4; i++) zoneColours[i].Background = new SolidColorBrush(LightStripPreview.Hex(z.Colours[i]));
    }

    // --- reading and sending ---

    internal async Task RefreshAsync()
    {
        if (busy || sending > 0) return;
        busy = true;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            LaptopInfo now;
            try { now = await LaptopClient.StatusAsync(cancel.Token); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { now = null; }
            if (sending == 0) Show(now);
        }
        finally { busy = false; }
    }

    internal void Show(LaptopInfo now)
    {
        chips.Children.Clear();
        if (now is not { Supported: true })
        {
            chips.Children.Add(PerformanceDetailBar.Chip(now == null ? "Hardware service not running" : now.Error ?? "This PC has no Lenovo laptop controls", "RiskHigh"));
            return;
        }
        info = now;
        filling = true;
        try
        {
            for (int i = 0; i < modeButtons.Length; i++)
            {
                modeButtons[i].Visibility = now.Modes.Contains(LaptopClient.Modes[i].Id) ? Visibility.Visible : Visibility.Collapsed;
                modeButtons[i].Tag = LaptopClient.Modes[i].Id == now.Mode ? "on" : null;
            }
            onBattery.IsChecked = now.Config.AllowOnBattery;
            chips.Children.Add(PerformanceDetailBar.Chip(now.Source switch { "adapter" => "On the power adapter", "low_wattage" => "Low-wattage charger", "battery" => "On battery", _ => "Power source unknown" }, now.Source == "adapter" ? "NetworkAllowed" : "TransferWarn"));
            foreach (string tool in now.Tools)
            {
                var chip = PerformanceDetailBar.Chip(tool + " is running", "TransferWarn");
                chip.ToolTip = "Switches and modes you pick here still work. Applying the preset and the automatic changes wait until it is closed, because it writes its own on the same events.";
                chips.Children.Add(chip);
            }
            if (now.Features.Any(f => f.Restart)) chips.Children.Add(PerformanceDetailBar.Chip("A restart is pending", "TransferWarn"));
            if (now.Error != null) chips.Children.Add(PerformanceDetailBar.Chip(now.Error, "RiskHigh"));
            BuildGroups();
            foreach (var f in now.Features)
                switch (controls.GetValueOrDefault(f.Id))
                {
                    case CheckBox box: box.IsChecked = f.State == "on"; box.IsEnabled = f.State != null; break;
                    case ComboBox combo when !combo.IsDropDownOpen: combo.SelectedItem = combo.Items.Cast<Choice>().FirstOrDefault(c => c.Id == f.State); combo.IsEnabled = f.State != null; break;
                }
            if (controls.GetValueOrDefault("precision_touchpad") is CheckBox pad) pad.IsChecked = DisplayActions.TouchpadLocked() == true;
            if (controls.GetValueOrDefault("refresh_rate") is ComboBox { IsDropDownOpen: false } rate && DisplayActions.Rates() is { } rates)
                rate.SelectedItem = rate.Items.Cast<Choice>().FirstOrDefault(c => c.Id == rates.Now.ToString(CultureInfo.InvariantCulture));
            ShowSource(now.Config);
            ShowFnHold();
            ShowKeyboard();
            ShowPreset();
        }
        finally { filling = false; }
    }

    Task Send(object fields) => Change(cancel => LaptopClient.SetAsync(fields, cancel));

    internal Task LastSend { get; private set; } = Task.CompletedTask;
    Task<LaptopAnswer> Change(Func<CancellationToken, Task<LaptopAnswer>> request)
    {
        var task = ChangeAsync(request);
        LastSend = task;
        return task;
    }

    async Task<LaptopAnswer> ChangeAsync(Func<CancellationToken, Task<LaptopAnswer>> request)
    {
        sending++;
        LaptopAnswer answer = null;
        string error = null;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            answer = await request(cancel.Token);
            if (answer == null) error = LaptopClient.Pipe.LastError ?? "The hardware service is not running.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { error = ex is OperationCanceledException ? "The hardware service did not answer; the change may or may not have been made." : ex.Message; }
        finally { sending--; }
        if (error != null) Say(error, "RiskHigh");
        else if (answer.NeedsRestart) Say("Applies after a restart", "TransferWarn");
        else Say(answer.Outcome switch { "applied" => answer.Message ?? "Applied", "saved" => answer.Message ?? "Saved", _ => answer.Message ?? "Refused" },
            answer.Done ? "NetworkAllowed" : answer.Outcome == "failed" ? "RiskHigh" : "TransferWarn");
        if (answer?.Info != null && sending == 0) Show(answer.Info);
        else if (error != null) await RefreshAsync();
        if (answer?.NeedsRestart == true) OfferRestart();
        return answer;
    }

    void Say(string text, string tone)
    {
        result.Children.Clear();
        foreach (string line in (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            result.Children.Add(PerformanceDetailBar.Chip(line, tone));
    }

    int Choose(string question, string detail, params string[] buttons)
    {
#if DEBUG
        if (ChooseForVerification != null) return ChooseForVerification(question, buttons);
#endif
        return PromptDialog.Choose(Window.GetWindow(this), question, detail, buttons);
    }

    void OfferRestart()
    {
        if (Window.GetWindow(this) is { IsVisible: false }) return; // Settings was closed meanwhile: the result chip and the service keep the pending restart
        // Later is the default button: Enter never restarts the PC.
        if (Choose("Restart now?", "The graphics mode changes when Windows restarts. Save your work first.", "Later", "Restart now") != 1) return;
#if DEBUG
        if (Settings.Profile != null) { RestartsForVerification++; return; }
#endif
        try { using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 0") { UseShellExecute = false, CreateNoWindow = true }); }
        catch (System.ComponentModel.Win32Exception ex) { Say("Windows did not restart: " + ex.Message, "RiskHigh"); }
    }

    // A slider sends its last value once it rests, not one request per step.
    readonly Dictionary<string, DispatcherTimer> later = [];
    void Later(string key, Action action)
    {
        if (later.Remove(key, out var running)) running.Stop();
        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        wait.Tick += (_, _) => { wait.Stop(); later.Remove(key); action(); };
        later[key] = wait;
        wait.Start();
    }
}
