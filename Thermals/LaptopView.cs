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
    readonly CheckBox aiMode = new() { Content = "Balance with games", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 2, 0, 4), Visibility = Visibility.Collapsed, ToolTip = "In Balance mode on mains power, applies the firmware's game sub-mode while a game runs" };
    readonly TextBlock graphicsNotifyNote = new() { FontSize = 11, Margin = new(0, 0, 0, 6), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    readonly CheckBox keepAwakeBox = new() { Content = "Keep graphics card awake", Margin = new(0, 3, 0, 5) };
    readonly CheckBox keepAwakeBatteryBox = new() { Content = "Also on battery", Margin = new(0, 2, 0, 5) };
    readonly ComboBox keepAwakePinBox = Combo("Performance state");
    readonly CheckBox syncBrightnessBox = new() { Content = "One brightness for all power plans", Margin = new(0, 4, 0, 5) };
    readonly WrapPanel chips = new() { Margin = new(0, 2, 0, 6) }, result = new() { Margin = new(0, 0, 0, 4) };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    // Power source card
    readonly CheckBox sourceRule = new() { Content = "Change the mode with the power source", Margin = new(0, 3, 0, 5) }, windowsMode = new() { Content = "Windows' power mode follows the laptop's", Margin = new(0, 3, 0, 5) };
    readonly ComboBox adapterMode = Combo("Mode on the power adapter"), batteryMode = Combo("Mode on battery");
    readonly StackPanel sourceRows = new() { Margin = new(0, 4, 0, 6) }, windowsRows = new() { Margin = new(0, 4, 0, 0) };
    readonly Dictionary<string, ComboBox> windowsChoices = [];
    // Switches and the keyboard backlight, built from what the laptop has
    readonly StackPanel groups = new();
    readonly LaptopAbout about = new();
    readonly Tuning.ModePlansSection modePlans = new(); // TUNE-02
    readonly Dictionary<string, FrameworkElement> controls = [];
    readonly StackPanel keyboardPanel = new();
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
    internal LaptopAbout AboutForVerification => about;
    internal Tuning.ModePlansSection ModePlansForVerification => modePlans;
    internal ComboBox PresetPlanForVerification => (presetPlan.Child as Grid)?.Children.OfType<ComboBox>().FirstOrDefault();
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
        Switched(aiMode, "ai_mode");
        page.Children.Add(Section("Power mode", new StackPanel { Children = { bar, onBattery, aiMode } }));
        AutomationProperties.SetName(chips, "Laptop state"); page.Children.Add(chips);
        AutomationProperties.SetName(result, "Laptop change result"); page.Children.Add(result);
        BuildPreset();
        BuildSource();
        page.Children.Add(modePlans);
        modePlans.Changed += () => _ = FollowHelper();
        BuildGraphicsCardSection();
        page.Children.Add(groups);
        BuildSpecialKeys();
        BuildPrograms();
        BuildToolkitImport();
        page.Children.Add(about);
        SetResourceReference(ForegroundProperty, "Palette.E8EEF6");
        timer.Tick += (_, _) => _ = RefreshAsync();
        IsVisibleChanged += (_, _) => { if (IsVisible) { timer.Start(); _ = RefreshAsync(); _ = ShowProgramsAsync(); ShowToolkitImport(); } else timer.Stop(); };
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
        row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) });
        row.Children.Add(control);
        if (control is WrapPanel)
        {
            // Under its label: an Auto column would give it all the width it asks for, so it never wrapped and left the label none.
            row.RowDefinitions.Add(new() { Height = GridLength.Auto });
            row.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetRow(control, 1);
            return row;
        }
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(control, 1);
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
        string shape = string.Join("|", info.Features.Select(f => f.Id + ":" + string.Join(",", f.States))) + "#" + info.Keyboard?.Kind + info.Keyboard?.Levels + "#" + info.PrecisionTouchpad + "#" + info.PresetsSupported
            + "#" + string.Join(",", facts.Rates?.Rates ?? []) + facts.Dynamic + facts.Brightness;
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

    /// The keys as the setting writes them, in its order (ThermalsSettings.FnHoldKey).
    static readonly Choice[] FnHolds =
    [
        new("", "Off"), new("ctrl", "Ctrl"), new("shift", "Shift"), new("alt", "Alt"), new("ctrl,shift", "Ctrl or Shift"), new("ctrl,alt", "Ctrl or Alt"), new("shift,alt", "Shift or Alt"), new("ctrl,shift,alt", "Any of the three"),
    ];

    FrameworkElement BuildFnHoldRow()
    {
        var hold = Combo("Release while held");
        controls["fn_hold"] = hold;
        ShowFnHold();
        Picked(hold, id => _ = SendFnHold(id));
        return Row("Release while held", hold, "While you hold the key, Fn lock is off, so it works with F1 to F12; it is back on when you let go");
    }

    async Task SendFnHold(string keys)
    {
        // The helper listens to the keys, so this is its setting, not the service's.
        ThermalsSettings.Set(ThermalsSettings.FnHoldKey, keys);
        // A helper with the Start menu or Win+E has its key hook already and sees the file change.
        if (Settings.Profile != null || Settings.OwnStartMenu || Settings.TakeWinE) return;
        try { await Agent.ApplyAsync(Environment.ProcessPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or System.ComponentModel.Win32Exception) { Say(ex.Message, "RiskHigh"); }
    }

    void ShowFnHold()
    {
        if (controls.GetValueOrDefault("fn_hold") is not ComboBox { IsDropDownOpen: false } hold) return;
        bool was = filling;
        filling = true;
        try { Fill(hold, FnHolds, ThermalsSettings.Read().FnHold); }
        finally { filling = was; }
    }

    static readonly Choice[] KeepAwakePins =
    [
        new("", "Automatic"), new("lowest", "Lowest"), new("highest", "Highest"),
    ];

    FrameworkElement keepAwakePinRow, graphicsCardSection;

    void BuildGraphicsCardSection()
    {
        var panel = new StackPanel();
        AutomationProperties.SetName(keepAwakeBox, "Keep graphics card awake");
        AutomationProperties.SetName(keepAwakeBatteryBox, "Keep graphics card awake also on battery");
        AutomationProperties.SetName(syncBrightnessBox, "One brightness for all power plans");
        Fill(keepAwakePinBox, KeepAwakePins, "");
        void Saved(CheckBox box, string key) => box.Click += (_, _) => _ = SaveHelperSetting(key, box.IsChecked == true ? "1" : "0");
        Saved(keepAwakeBox, ThermalsSettings.KeepAwakeKey);
        Saved(keepAwakeBatteryBox, ThermalsSettings.KeepAwakeBatteryKey);
        Saved(syncBrightnessBox, ThermalsSettings.SyncBrightnessKey);
        Picked(keepAwakePinBox, id => _ = SaveHelperSetting(ThermalsSettings.KeepAwakePinKey, id));
        panel.Children.Add(keepAwakeBox);
        panel.Children.Add(keepAwakeBatteryBox);
        panel.Children.Add(keepAwakePinRow = Row("Performance state", keepAwakePinBox));
        page.Children.Add(graphicsCardSection = Section("Graphics card", panel));
    }

    /// The helper does these. A running one follows the file; it is started or ended only when that changes with the setting.
    async Task SaveHelperSetting(string key, string value)
    {
        ThermalsSettings.Set(key, value);
        ShowHelperOptions();
        await FollowHelper();
    }

    async Task FollowHelper()
    {
        if (Settings.Profile != null) return;
        try { if (await Task.Run(() => Agent.IsReady != Agent.Wanted)) await Agent.ApplyAsync(Environment.ProcessPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or System.ComponentModel.Win32Exception) { Say(ex.Message, "RiskHigh"); }
    }

    void ShowHelperOptions()
    {
        bool was = filling;
        filling = true;
        try
        {
            var t = ThermalsSettings.Read();
            keepAwakeBox.IsChecked = t.KeepAwake;
            keepAwakeBatteryBox.IsChecked = t.KeepAwakeBattery;
            keepAwakeBatteryBox.Visibility = keepAwakePinRow.Visibility = t.KeepAwake ? Visibility.Visible : Visibility.Collapsed;
            graphicsCardSection.Visibility = t.KeepAwake || facts.Nvidia ? Visibility.Visible : Visibility.Collapsed;
            if (!keepAwakePinBox.IsDropDownOpen) Fill(keepAwakePinBox, KeepAwakePins, t.KeepAwakePin);
            syncBrightnessBox.IsChecked = t.SyncBrightness;
        }
        finally { filling = was; }
    }

    /// What Windows says about the display and the graphics card, read away from the window's thread.
    sealed record DisplayFacts((int Now, int[] Rates)? Rates, bool Dynamic, bool DynamicNow, bool Brightness, bool Nvidia)
    {
        static bool? nvidia; // a laptop's card does not change while Pathweft runs
        internal static DisplayFacts Read() => new(DisplayActions.Rates(), DisplayActions.DynamicRateSupported(), DisplayActions.IsDynamicRateActive(),
            Automations.AutomationDisplay.BrightnessSupported(), nvidia ??= GraphicsCards.NvapiGraphicsCardReader.HasActiveNvidiaDisplayAdapter(out _) != false);
    }
    DisplayFacts facts = new(null, false, false, false, false);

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
        graphicsNotifyNote.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        (graphicsNotifyNote.Parent as Panel)?.Children.Remove(graphicsNotifyNote);
        rows.Children.Add(graphicsNotifyNote);

        if (facts.Rates is { Rates.Length: > 1 } rates) BuildRates(rows, rates.Rates, facts.Dynamic);

        (syncBrightnessBox.Parent as Panel)?.Children.Remove(syncBrightnessBox);
        if (facts.Brightness) rows.Children.Add(syncBrightnessBox);
        var off = new Button { Content = "Turn off displays", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 0, 0), ToolTip = "Every display goes dark until you move the mouse or press a key" };
        off.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(off, "Turn off displays");
        // After the click ends, so letting the mouse button go does not turn them on again.
        off.Click += async (_, _) => { await Task.Delay(500); DisplayActions.TurnOff(); };
        controls["displays_off"] = off;
        rows.Children.Add(off);
    }

    void BuildRates(StackPanel rows, int[] rates, bool dyn)
    {
        var combo = Combo("Refresh rate");
        foreach (int rate in rates) combo.Items.Add(new Choice(rate.ToString(CultureInfo.InvariantCulture), rate + " Hz"));
        if (dyn) combo.Items.Add(new Choice("dynamic", "Dynamic"));
        Picked(combo, id =>
        {
            string error = id == "dynamic"
                ? DisplayActions.SetDynamicRate(true)
                : DisplayActions.SetRate(int.Parse(id, CultureInfo.InvariantCulture));
            if (error != null) Say(error, "RiskHigh"); else Say("Applied", "NetworkAllowed");
        });
        controls["refresh_rate"] = combo;
        rows.Children.Add(Row("Refresh rate", combo, "The built-in display"));

        // MODE-03: left-out rates for Quick controls and Fn+R (at least one must stay).
        var cyclePanel = new WrapPanel { Margin = new(0, 2, 0, 6) };
        var (excluded, skipDyn) = DisplayActions.LoadExcludedRates();
        var boxes = new List<(string Token, CheckBox Box)>();
        foreach (int rate in rates)
        {
            string token = rate.ToString(CultureInfo.InvariantCulture);
            var cb = new CheckBox { Content = rate + " Hz", IsChecked = !excluded.Contains(rate), Margin = new(0, 0, 12, 4) };
            boxes.Add((token, cb));
            cyclePanel.Children.Add(cb);
        }
        if (dyn)
        {
            var cb = new CheckBox { Content = "Dynamic", IsChecked = !skipDyn, Margin = new(0, 0, 12, 4) };
            boxes.Add(("dynamic", cb));
            cyclePanel.Children.Add(cb);
        }
        foreach (var (token, cb) in boxes)
        {
            cb.Click += (_, _) =>
            {
                var nextExcluded = boxes.Where(x => x.Token != "dynamic" && x.Box.IsChecked != true).Select(x => int.Parse(x.Token, CultureInfo.InvariantCulture)).ToArray();
                bool nextSkipDyn = boxes.Any(x => x.Token == "dynamic" && x.Box.IsChecked != true);
                if (!DisplayActions.SetExcludedRates(nextExcluded, nextSkipDyn))
                {
                    cb.IsChecked = true;
                    Say("At least one refresh rate must stay available.", "TransferWarn");
                }
            };
        }
        rows.Children.Add(Row("Include in Fn+R and Quick controls", cyclePanel));
    }

    // Keyboard backlight controls live in LaptopView.Keyboard.cs (LN-06, LN-12, LN-15).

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
            if (now is { Supported: true }) facts = await Task.Run(DisplayFacts.Read);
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
        about.UpdateCapabilities(now);
        modePlans.Update(now.Modes);
        filling = true;
        try
        {
            for (int i = 0; i < modeButtons.Length; i++)
            {
                modeButtons[i].Visibility = now.Modes.Contains(LaptopClient.Modes[i].Id) ? Visibility.Visible : Visibility.Collapsed;
                modeButtons[i].Tag = LaptopClient.Modes[i].Id == now.Mode ? "on" : null;
            }
            onBattery.IsChecked = now.Config.AllowOnBattery;
            aiMode.Visibility = now.AiSupported ? Visibility.Visible : Visibility.Collapsed;
            aiMode.IsChecked = now.AiMode;
            // The helper names the running game while the service's switch is on, so it has a copy of it.
            if (now.AiMode != ThermalsSettings.Read().GameBalance) _ = SaveHelperSetting(ThermalsSettings.GameBalanceKey, now.AiMode ? "1" : "0");
            if (now.GraphicsNotify is { Message.Length: > 0 } gn && gn.State != "idle")
            {
                graphicsNotifyNote.Text = gn.Message;
                graphicsNotifyNote.Visibility = Visibility.Visible;
            }
            else
            {
                graphicsNotifyNote.Visibility = Visibility.Collapsed;
            }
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
            if (controls.GetValueOrDefault("refresh_rate") is ComboBox { IsDropDownOpen: false } rate && facts.Rates is { } rates)
            {
                string activeId = facts.DynamicNow ? "dynamic" : rates.Now.ToString(CultureInfo.InvariantCulture);
                rate.SelectedItem = rate.Items.Cast<Choice>().FirstOrDefault(c => c.Id == activeId);
            }
            ShowSource(now.Config);
            ShowHelperOptions();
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
