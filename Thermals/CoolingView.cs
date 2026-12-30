using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer.Thermals;

// THERM-19: the Thermals page's Cooling tab. The hardware service controls the cooler (THERM-14..16); this view reads
// cooler_status once a second while shown and sends each change as cooler_set or cooler_curve. Modes in the Protect-style
// pill (curve, gear, fixed speed), the state as chips, the curve editor, the gear and level pills, the fixed speed, the
// lights and the device options; every answer is a chip (applied, saved for later, or the service's refusal).
// THERM-34 (owner, 2026-12-16: the tab looked cluttered): the tab keeps the switch, the mode, Disconnect, the state and the
// curve, gear or speed, with Cooler settings at the right; the lights, the cooler options, Sensors, Schedules, Share curves,
// Device information and Import THRM settings are the same view in its settings layout in Settings, Thermals, Cooler.
internal sealed partial class CoolingView : Grid
{
    readonly bool settingsPage;
    readonly Button settingsLink = new() { Content = "Cooler settings", Margin = new(8, 0, 0, 6), VerticalAlignment = VerticalAlignment.Top };
    readonly StackPanel lower = new() { Margin = new(0, 10, 0, 0) };
    static readonly (string Id, string Glyph, string Label)[] ModeTabs = [("curve", "", "Fan curve"), ("gear", "", "Gear"), ("fixed", "", "Fixed speed")];
    readonly CheckBox enable = new() { Content = "Pathweft controls the cooler", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 16, 6) };
    readonly Button import = new() { Content = "Import THRM settings", Margin = new(8, 0, 0, 6), VerticalAlignment = VerticalAlignment.Center };
    // THERM-29: Connect and Disconnect, as THRM's buttons; Disconnect keeps the cooler closed until Connect.
    // THERM-30: the cooler's own description (THRM's device information), shown on request.
    readonly Button deviceInfo = new() { Content = "Device information", Margin = new(0, 2, 8, 6), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    readonly Button deviceRefresh = new() { Content = "Refresh", Margin = new(0, 4, 0, 6), HorizontalAlignment = HorizontalAlignment.Left };
    readonly Grid deviceGrid = new();
    readonly StackPanel devicePanel = new() { Visibility = Visibility.Collapsed, Margin = new(0, 0, 0, 6) };
    string[] deviceRows = [];
    readonly Button connection = new() { Content = "Disconnect", Margin = new(8, 0, 0, 6), VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    readonly Button[] modeButtons;
    readonly WrapPanel chips = new() { Margin = new(0, 2, 0, 6) };
    readonly WrapPanel result = new() { Margin = new(0, 0, 0, 4) };
    readonly ContentControl body = new();
    // Curve
    readonly CoolerCurveChart chart = new();
    readonly ComboBox profile = new() { MinWidth = 140, Margin = new(0, 0, 8, 6), DisplayMemberPath = "Name" };
    readonly Button[] sourceButtons;
    readonly Button save = new() { Content = "Save curve", Margin = new(0, 0, 8, 6) }, revert = new() { Content = "Undo changes", Margin = new(0, 0, 8, 6) },
        newCurve = new() { Content = "New curve", Margin = new(0, 0, 8, 6) }, deleteCurve = new() { Content = "Delete curve", Margin = new(0, 0, 8, 6) },
        // THERM-44 (THRM's curve profiles): rename and reset to the default curve.
        renameCurve = new() { Content = "Rename", Margin = new(0, 0, 8, 6) }, resetCurve = new() { Content = "Reset curve", Margin = new(0, 0, 8, 6) };
    // THERM-44: the learned adjustments as numbers, one chip per adjusted point.
    readonly WrapPanel learnedChips = new() { VerticalAlignment = VerticalAlignment.Center };
    // THERM-44 (THRM's gear RPM editor): each gear's three speeds, saved together; Reset speeds puts the defaults back.
    readonly TextBox[][] gearSpeeds = Enumerable.Range(0, 4).Select(_ => Enumerable.Range(0, 3).Select(_ => new TextBox { Width = 70, Margin = new(0, 0, 8, 4), VerticalContentAlignment = VerticalAlignment.Center }.Styled()).ToArray()).ToArray();
    readonly Button editSpeeds = new() { Content = "Gear speeds", Margin = new(0, 8, 8, 6) }, saveSpeeds = new() { Content = "Save speeds", Margin = new(0, 4, 8, 6) },
        resetSpeeds = new() { Content = "Reset speeds", Margin = new(0, 4, 8, 6) };
    readonly StackPanel speedsPanel = new() { Visibility = Visibility.Collapsed };
    // Audit issue 136: cells typed in keep their text through status refreshes until the speeds are saved or reset.
    readonly bool[][] speedEdited = Enumerable.Range(0, 4).Select(_ => new bool[3]).ToArray();
    // Verification: the dialogs' answers without showing them (a check never opens a blocking dialog).
    internal Func<string, string, string> AskForVerification;
    internal Func<string, string[], int> ChooseForVerification;
    CoolerCurveInfo shownProfile;
    readonly Grid curvePanel = new();
    // THERM-26/40: learning from steady temperatures and its running state.
    readonly CheckBox learning = new() { Content = "Learn from the temperatures", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 6) };
    readonly TextBlock learningStatus = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 6), Visibility = Visibility.Collapsed };
    readonly Button[] biasButtons;
    readonly Border biasPill;
    readonly Button resetLearning = new() { Content = "Forget learned", Margin = new(0, 0, 8, 6) };
    // THERM-31: the curve's own target temperature, and the Sensors panel (THRM's temperature selection and sampling).
    readonly ComboBox targetTemp = new() { MinWidth = 110, Margin = new(0, 0, 8, 6), DisplayMemberPath = "Name" };
    readonly Button sensorsButton = new() { Content = "Sensors", Margin = new(0, 2, 8, 6), HorizontalAlignment = HorizontalAlignment.Left };
    readonly StackPanel sensorsPanel = new() { Visibility = Visibility.Collapsed, Margin = new(0, 0, 0, 6) };
    readonly WrapPanel cpuSensorRows = new() { Margin = new(0, 0, 0, 4) };
    readonly Dictionary<string, CheckBox> cpuChecks = new(StringComparer.OrdinalIgnoreCase);
    readonly ComboBox gpuCard = new() { MinWidth = 180, Margin = new(0, 0, 8, 6), DisplayMemberPath = "Name" },
        gpuSensor = new() { MinWidth = 180, Margin = new(0, 0, 8, 6), DisplayMemberPath = "Name" },
        updateEvery = new() { MinWidth = 110, Margin = new(0, 0, 8, 6), DisplayMemberPath = "Name" },
        smoothing = new() { MinWidth = 150, Margin = new(0, 0, 8, 6), DisplayMemberPath = "Name" };
    readonly CheckBox readGpu = new() { Content = "Read the graphics card", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 16, 6) },
        filterSpikes = new() { Content = "Ignore short spikes", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 16, 6) };
    string sensorShape;
    // THERM-32: the Schedules panel (THRM's time-based curves), the Share panel (curve share codes) and the Flydigi Space
    // Station compatibility setting among the device options.
    readonly Button schedulesButton = new() { Content = "Schedules", Margin = new(0, 2, 8, 6), HorizontalAlignment = HorizontalAlignment.Left },
        shareButton = new() { Content = "Share curves", Margin = new(0, 2, 8, 6), HorizontalAlignment = HorizontalAlignment.Left };
    readonly StackPanel schedulesPanel = new() { Visibility = Visibility.Collapsed, Margin = new(0, 0, 0, 6) },
        scheduleRows = new() { Margin = new(0, 0, 0, 4) },
        sharePanel = new() { Visibility = Visibility.Collapsed, Margin = new(0, 0, 0, 6) };
    readonly CheckBox scheduleOn = new() { Content = "Switch curves on a schedule", Margin = new(0, 3, 16, 6) };
    readonly Button addRule = new() { Content = "Add period", Margin = new(0, 0, 8, 6), HorizontalAlignment = HorizontalAlignment.Left };
    readonly List<ScheduleRow> rules = [];
    Task flydigiUndoing = Task.CompletedTask;
    string scheduleShape;
    readonly TextBox shareCode = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 90, Margin = new(0, 0, 8, 6), VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        pasteCode = new() { TextWrapping = TextWrapping.Wrap, MaxHeight = 90, MinWidth = 320, Margin = new(0, 0, 8, 6), AcceptsReturn = true, MaxLength = CoolerClient.MaxShareCode, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly Button exportCode = new() { Content = "Show code", Margin = new(0, 0, 8, 6) }, copyCode = new() { Content = "Copy", Margin = new(0, 0, 8, 6), IsEnabled = false },
        importCode = new() { Content = "Import code", Margin = new(0, 0, 8, 6) };
    readonly CheckBox flydigiCompat = new() { Content = "Space Station compatibility", Margin = new(0, 3, 16, 3), Visibility = Visibility.Collapsed };
    // THERM-42 (THRM's Legion Fn+Q takeover): the laptop's power mode picks the gear; one choice per mode.
    static readonly string[] FnQModes = ["Quiet", "Balance", "Performance", "Extreme", "GodMode"];
    readonly CheckBox fnq = new() { Content = "Fn+Q picks the cooler gear", Margin = new(0, 3, 16, 3), Visibility = Visibility.Collapsed };
    readonly StackPanel fnqRows = new() { Visibility = Visibility.Collapsed, Margin = new(0, 2, 0, 4) };
    readonly Dictionary<string, ComboBox> fnqChoices = [];
    readonly TextBlock flydigiState = new() { Margin = new(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    readonly Button flydigiUndo = new() { Content = "Put the earlier rules back", Margin = new(0, 0, 8, 6), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    /// The curve an unsaved edit belongs to: a schedule may make another curve active meanwhile, and Save curve still saves
    /// the edit to the curve it was made on.
    string editedProfile;
    // Gear
    readonly Button[] gearButtons, levelButtons;
    readonly StackPanel gearPanel = new();
    // Fixed
    readonly Slider speed = new() { Minimum = 0, Maximum = CoolerClient.MaxRpm, TickFrequency = 100, IsSnapToTickEnabled = true, Width = 320, VerticalAlignment = VerticalAlignment.Center, SmallChange = 100, LargeChange = 500 };
    readonly TextBlock speedText = new() { MinWidth = 90, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 10, 0) };
    readonly Button setSpeed = new() { Content = "Set speed", VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel fixedPanel = new();
    // Lights and device
    readonly ComboBox lights = new() { MinWidth = 150, Margin = new(0, 0, 8, 6), DisplayMemberPath = "Name" };
    readonly Slider brightness = new() { Minimum = 0, Maximum = 100, TickFrequency = 5, IsSnapToTickEnabled = true, Width = 160, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 6) };
    readonly TextBlock brightnessText = new() { MinWidth = 40, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 6) };
    readonly Button[] speedButtons;
    readonly Border speedPill;
    readonly CheckBox gearLight = new() { Content = "Gear light", Margin = new(0, 3, 16, 3) }, powerOn = new() { Content = "Start with the PC", Margin = new(0, 3, 16, 3) },
        sleepOff = new() { Content = "Fan and lights off while asleep", Margin = new(0, 3, 16, 3) },
        laptopFollow = new() { Content = "Laptop fans follow the cooler", Margin = new(0, 3, 16, 3), Visibility = Visibility.Collapsed },
        followButton = new() { Content = "Keep settings after reconnect", IsChecked = true, Margin = new(0, 3, 16, 3) };
    readonly ComboBox startStop = new() { DisplayMemberPath = "Name" };
    // THERM-47: the switch turns the cooler's smart start/stop on or off; the timing row shows only while it is on.
    readonly CheckBox startStopOn = new() { Content = "Smart start/stop", Margin = new(0, 3, 16, 3) };
    Grid startStopRow;
    Task startStopAction = Task.CompletedTask;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    CoolerInfo info;
    string shownConfig;
    bool busy, filling, dirty, deviceLoading;
    // Audit issue 113: changes on their way to the service; a poll meanwhile leaves the switch as the click set it.
    int sending;
    string mode = "curve";

    internal CoolingView(bool settingsPage = false)
    {
        this.settingsPage = settingsPage;
        // On the Settings page its buttons look like the others there; in the Thermals view they keep that view's look (#896).
        if (settingsPage) Resources["AuxiliaryAction"] = FindResource("Tab");
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            RowDefinitions.Add(new() { Height = h });

        // Row 0: the switch, the mode pill and Import.
        var bar = new WrapPanel();
        AutomationProperties.SetName(enable, "Pathweft controls the cooler");
        enable.ToolTip = "The hardware service drives the cooler's fan and lights. THRM must be closed first.";
        enable.Click += (_, _) => _ = Send(new { enabled = enable.IsChecked == true });
        bar.Children.Add(enable);
        modeButtons = ModeTabs.Select(m =>
        {
            var b = PerformancePanel.NetworkSegment(new Button(), m.Glyph, m.Label, "Cooler mode: " + m.Label);
            b.Click += (_, _) => _ = PickMode(m.Id);
            return b;
        }).ToArray();
        var pill = PerformancePanel.NetworkPill(modeButtons); pill.Margin = new(0, 0, 12, 6); pill.HorizontalAlignment = HorizontalAlignment.Left;
        bar.Children.Add(pill);
        import.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(import, "Import THRM settings");
        import.ToolTip = "Reads THRM's settings (curves, learned adjustments, gears, lights, options) and keeps the on or off state";
        import.Click += (_, _) => _ = Import();
        connection.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(connection, "Connect or disconnect the cooler");
        connection.Click += (_, _) => _ = Send(new { connection = info?.State == "connected" ? "disconnect" : "connect" });
        if (settingsPage)
        {
            // THERM-34: Settings, Thermals, Cooler starts with the switch and Import THRM settings. Audit issue 115: both stay
            // off until the hardware service answers with the settings (Fill).
            var top = new WrapPanel();
            import.Margin = new(0, 0, 0, 6);
            enable.IsEnabled = import.IsEnabled = false;
            bar.Children.Remove(enable); top.Children.Add(enable); top.Children.Add(import);
            Children.Add(top);
        }
        else
        {
            // The switch and the mode at the left, Disconnect and Cooler settings at the right (THERM-34; Import THRM
            // settings had this place, owner, 2026-12-15, and moved to the settings with the other options).
            var top = new DockPanel();
            settingsLink.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(settingsLink, "Cooler settings");
            settingsLink.ToolTip = "The lights, the cooler options, Sensors, Schedules, Share curves, Device information and Import THRM settings, in Settings → Thermals → Cooler";
            settingsLink.Click += (_, _) => (Window.GetWindow(this) as MainWindow)?.OpenCoolerSettings();
            DockPanel.SetDock(settingsLink, Dock.Right); DockPanel.SetDock(connection, Dock.Right);
            AddCoolingTests(bar);
            top.Children.Add(settingsLink); top.Children.Add(connection); top.Children.Add(bar);
            Children.Add(top);
        }
        AutomationProperties.SetName(chips, "Cooler state"); SetRow(chips, 1); Children.Add(chips);
        AutomationProperties.SetName(result, "Cooler change result");
        BuildRecovery();

        // Curve panel: its toolbar, then the editor.
        curvePanel.RowDefinitions.Add(new() { Height = GridLength.Auto }); curvePanel.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var tools = new WrapPanel();
        profile.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(profile, "Fan curve"); profile.ToolTip = "The active fan curve";
        profile.SelectionChanged += (_, _) => { if (!filling && profile.SelectedItem is CoolerCurveInfo c) _ = SwitchCurve(c); };
        tools.Children.Add(profile);
        sourceButtons = new[] { ("max", "Hottest"), ("cpu", "CPU"), ("gpu", "GPU") }.Select(s =>
        {
            var b = PerformancePanel.NetworkSegment(new Button(), "", s.Item2, "Curve temperature: " + s.Item2);
            b.ToolTip = s.Item1 == "max" ? "The hotter of the CPU and the GPU" : "The " + s.Item2 + " temperature (the other when it cannot be read)";
            b.Click += (_, _) => _ = Send(new { temp_source = s.Item1 });
            return b;
        }).ToArray();
        var sources = PerformancePanel.NetworkPill(sourceButtons); sources.Margin = new(0, 0, 8, 6);
        tools.Children.Add(sources);
        foreach (var b in new[] { save, revert, newCurve, renameCurve, resetCurve, deleteCurve }) { b.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(b, (string)b.Content); tools.Children.Add(b); }
        renameCurve.ToolTip = "Gives this curve another name"; resetCurve.ToolTip = "Puts the default curve's points in this curve";
        save.ToolTip = "Sends the edited curve to the cooler"; revert.ToolTip = "Back to the saved curve";
        newCurve.ToolTip = "A copy of this curve as a new one"; deleteCurve.ToolTip = "Removes this curve";
        save.Click += (_, _) => _ = SaveCurve();
        revert.Click += (_, _) => { dirty = false; editedProfile = null; shownConfig = null; Fill(); };
        newCurve.Click += (_, _) => _ = NewCurve();
        renameCurve.Click += (_, _) => _ = RenameCurve();
        resetCurve.Click += (_, _) => _ = ResetCurve();
        deleteCurve.Click += (_, _) => _ = DeleteCurve();
        // THERM-26: learning (THRM's smart control): the switch, the bias and Forget learned, in the curve's toolbar.
        AutomationProperties.SetName(learning, "Learn from the temperatures");
        learning.ToolTip = "When a temperature holds steady, Pathweft nudges that curve point's speed: up when it is above the target temperature, down when it is well below. The learned curve shows dashed";
        learning.Click += (_, _) => _ = Send(new { learning = learning.IsChecked == true });
        tools.Children.Add(learning);
        learningStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        tools.Children.Add(learningStatus);
        targetTemp.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(targetTemp, "Target temperature");
        targetTemp.ToolTip = "The temperature this curve aims for: learning speeds up above it and slows down well below it, and the spike filter measures from it";
        for (int c = 45; c <= 90; c++) targetTemp.Items.Add(new Choice(c.ToString(CultureInfo.InvariantCulture), $"Target {c}°C"));
        targetTemp.SelectionChanged += (_, _) => { if (!filling && targetTemp.SelectedItem is Choice c) _ = Send(new { target_temp = int.Parse(c.Id, CultureInfo.InvariantCulture) }); };
        tools.Children.Add(targetTemp);
        biasButtons = new[] { ("balanced", "Balanced", "Learns both faster and slower speeds"), ("cooling", "Cooler", "Learns only faster speeds"), ("quiet", "Quieter", "Learns only slower speeds") }.Select(b =>
        {
            var button = PerformancePanel.NetworkSegment(new Button(), "", b.Item2, "Learning: " + b.Item2);
            button.ToolTip = b.Item3;
            button.Click += (_, _) => _ = Send(new { learning_bias = b.Item1 });
            return button;
        }).ToArray();
        biasPill = PerformancePanel.NetworkPill(biasButtons); biasPill.Margin = new(0, 0, 8, 6);
        tools.Children.Add(biasPill);
        resetLearning.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(resetLearning, "Forget learned");
        resetLearning.ToolTip = "Clears this curve's learned adjustments";
        resetLearning.Click += (_, _) => _ = Send(new { reset_learning = true });
        tools.Children.Add(resetLearning);
        AutomationProperties.SetName(learnedChips, "Learned adjustments");
        learnedChips.ToolTip = "What learning added to (or took from) each point's speed";
        tools.Children.Add(learnedChips);
        curvePanel.Children.Add(tools);
        chart.ToolTip = "Drag a point to change it; double-click to add one; right-click a point to remove it";
        chart.Changed += () => { if (!dirty) editedProfile = info?.Config?.ActiveProfile; dirty = true; Buttons(); };
        SetRow(chart, 1); curvePanel.Children.Add(chart);

        // Gear panel: the gear and level pills.
        gearButtons = CoolerClient.Gears.Select((g, i) =>
        {
            var b = PerformancePanel.NetworkSegment(new Button(), "", CoolerClient.GearNames[i], "Gear: " + CoolerClient.GearNames[i]);
            b.Click += (_, _) => _ = Send(new { gear = g });
            return b;
        }).ToArray();
        levelButtons = CoolerClient.Levels.Select(l =>
        {
            var b = PerformancePanel.NetworkSegment(new Button(), "", CoolerClient.LevelName(l), "Level: " + CoolerClient.LevelName(l));
            b.Click += (_, _) => _ = Send(new { level = l });
            return b;
        }).ToArray();
        var gearPill = PerformancePanel.NetworkPill(gearButtons); gearPill.HorizontalAlignment = HorizontalAlignment.Left; gearPill.Margin = new(0, 0, 0, 8);
        var levelPill = PerformancePanel.NetworkPill(levelButtons); levelPill.HorizontalAlignment = HorizontalAlignment.Left;
        gearPanel.Children.Add(gearPill); gearPanel.Children.Add(levelPill);
        editSpeeds.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(editSpeeds, "Gear speeds");
        editSpeeds.ToolTip = "The speed of each gear's Low, Medium and High levels";
        editSpeeds.Click += (_, _) => speedsPanel.Visibility = speedsPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        editSpeeds.HorizontalAlignment = HorizontalAlignment.Left;
        gearPanel.Children.Add(editSpeeds);
        var speedGrid = new Grid();
        speedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        for (int c = 0; c < 3; c++) speedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int r = 0; r <= 4; r++) speedGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int c = 0; c < 3; c++)
        {
            var head = new TextBlock { Text = CoolerClient.LevelName(CoolerClient.Levels[c]), Margin = new(0, 0, 8, 2) };
            head.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            Grid.SetColumn(head, c + 1); speedGrid.Children.Add(head);
        }
        for (int r = 0; r < 4; r++)
        {
            var name = new TextBlock { Text = CoolerClient.GearNames[r], VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(name, r + 1); speedGrid.Children.Add(name);
            for (int c = 0; c < 3; c++)
            {
                var box = gearSpeeds[r][c];
                int gr = r, lv = c;
                box.TextChanged += (_, _) => { if (!filling) speedEdited[gr][lv] = true; };
                AutomationProperties.SetName(box, $"{CoolerClient.GearNames[r]} {CoolerClient.LevelName(CoolerClient.Levels[c])} RPM");
                box.ToolTip = "RPM, 800 to 5,000; each speed at least the one before it";
                Grid.SetRow(box, r + 1); Grid.SetColumn(box, c + 1); speedGrid.Children.Add(box);
            }
        }
        speedsPanel.Children.Add(speedGrid);
        var speedActions = new WrapPanel();
        foreach (var b in new[] { saveSpeeds, resetSpeeds }) { b.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(b, (string)b.Content); speedActions.Children.Add(b); }
        saveSpeeds.ToolTip = "Sends these speeds to the cooler (it rounds each one up so no level is slower than the one before)";
        resetSpeeds.ToolTip = "Puts the default speeds back";
        saveSpeeds.Click += (_, _) => _ = SaveSpeeds();
        resetSpeeds.Click += (_, _) => _ = ResetSpeeds();
        speedsPanel.Children.Add(speedActions);
        gearPanel.Children.Add(speedsPanel);

        // Fixed panel: the speed slider and Set speed.
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        AutomationProperties.SetName(speed, "Fixed fan speed");
        speed.ValueChanged += (_, _) => speedText.Text = ((int)speed.Value).ToString("N0", CultureInfo.CurrentCulture) + " RPM";
        setSpeed.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(setSpeed, "Set speed");
        setSpeed.Click += (_, _) => _ = Send(new { rpm = (int)speed.Value });
        speedText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        row.Children.Add(speed); row.Children.Add(speedText); row.Children.Add(setSpeed);
        fixedPanel.Children.Add(row);
        if (!settingsPage) { SetRow(body, 3); Children.Add(body); }

        // Row 4: lights and the device options (THERM-34: the settings layout only).
        lower.Children.Add(Label("Lights"));
        var lightRow = new WrapPanel();
        lights.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(lights, "Light mode");
        foreach (var l in CoolerClient.Lights) lights.Items.Add(new Choice(l.Id, l.Name));
        lights.SelectionChanged += (_, _) => EditLights();
        lightRow.Children.Add(lights);
        AutomationProperties.SetName(brightness, "Light brightness"); brightness.ToolTip = "Brightness";
        brightness.ValueChanged += (_, _) => { brightnessText.Text = (int)brightness.Value + "%"; EditLights(); };
        brightnessText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        lightRow.Children.Add(brightness); lightRow.Children.Add(brightnessText);
        speedButtons = new[] { ("slow", "Slow"), ("medium", "Medium"), ("fast", "Fast") }.Select(s =>
        {
            var b = PerformancePanel.NetworkSegment(new Button(), "", s.Item2, "Light speed: " + s.Item2);
            b.Click += (_, _) => { draftLightSpeed = s.Item1; EditLights(); };
            return b;
        }).ToArray();
        speedPill = PerformancePanel.NetworkPill(speedButtons); speedPill.Margin = new(0, 0, 8, 6);
        lightRow.Children.Add(speedPill);
        lightControls.Children.Add(lightRow);
        if (settingsPage) BuildLightEditor();
        lower.Children.Add(Label("Cooler options"));
        var device = new WrapPanel();
        gearLight.ToolTip = "The light that shows the gear on the cooler"; powerOn.ToolTip = "The cooler starts its fan when the PC powers on";
        sleepOff.ToolTip = "Before sleep the fan stops and the lights go off; on wake Pathweft takes control again";
        gearLight.Click += (_, _) => _ = Send(new { gear_light = gearLight.IsChecked == true });
        powerOn.Click += (_, _) => _ = Send(new { power_on_start = powerOn.IsChecked == true });
        sleepOff.Click += (_, _) => _ = Send(new { suspend_turn_off = sleepOff.IsChecked == true });
        followButton.ToolTip = "After an automatic reconnect, Pathweft reapplies its settings and the cooler’s button does not turn off the curve. Off: the cooler keeps its own settings until you apply a change, and its button turns off the curve.";
        followButton.Click += (_, _) => keepSettingsAction = SendKeepSettings();
        // THERM-24: a Lenovo laptop's own fans run at the same share of their top speed as the cooler (off by default).
        laptopFollow.ToolTip = "The laptop's own fans run at the same share of their top speed as the cooler (80% of the cooler's top speed on its power now sets them to 80% of theirs); on the fan curve each step of the laptop's one fan table follows the hotter of its CPU and GPU temperatures. Works while the laptop is in its Custom power mode; turning it off puts the laptop's earlier fan table back";
        laptopFollow.Click += (_, _) => _ = Send(new { laptop_follow = laptopFollow.IsChecked == true });
        // THERM-32 (THRM flydigicompat; off by default as THRM's default).
        flydigiCompat.ToolTip = "Gives the cooler's device entries THRM's access rule, so Flydigi Space Station, which runs as a service, can no longer open the cooler while Pathweft drives it. Turning it off puts the entries' earlier rule back. Takes effect after the cooler is plugged in again";
        flydigiCompat.Click += (_, _) => _ = Send(new { flydigi_compat = flydigiCompat.IsChecked == true });
        fnq.ToolTip = "When you change the laptop's power mode with Fn+Q, the cooler turns to the gear chosen for that mode below (automatic control turns off, as when you pick a gear). Pathweft only reads the power mode";
        fnq.Click += (_, _) => { bool on = fnq.IsChecked == true; _ = Send(new { fnq = new { enabled = on, take_over = on } }); };
        foreach (var b in new[] { gearLight, powerOn, sleepOff, followButton, laptopFollow, flydigiCompat, fnq }) { AutomationProperties.SetName(b, (string)b.Content); device.Children.Add(b); }
        foreach (var mode in FnQModes)
        {
            var fnqRow = new Grid { Margin = new(0, 2, 0, 2) };
            fnqRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fnqRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            string label = mode == "GodMode" ? "Custom power mode" : mode == "Balance" ? "Balanced power mode" : mode + " power mode";
            fnqRow.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) });
            var combo = new ComboBox { DisplayMemberPath = "Name" };
            combo.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(combo, label);
            foreach (var g in CoolerClient.Gears)
                foreach (var l in CoolerClient.Levels)
                    combo.Items.Add(new Choice(g + "/" + l, char.ToUpperInvariant(g[0]) + g[1..] + ", " + l));
            string m = mode;
            combo.SelectionChanged += (_, _) =>
            {
                if (filling || combo.SelectedItem is not Choice c) return;
                var parts = c.Id.Split('/');
                _ = Send(new { fnq = new { mapping = new Dictionary<string, object> { [m] = new { gear = parts[0], level = parts[1] } } } });
            };
            Grid.SetColumn(combo, 1);
            fnqRow.Children.Add(combo);
            fnqChoices[mode] = combo;
            fnqRows.Children.Add(fnqRow);
        }
        // THERM-47 (owner 2026-12-18): a switch, as Alerts' switches, and when it is on a "Stops" row with At once and Delayed
        // (THRM: "Choose when cooling stops after the system shuts down"). Off is the feature turned off, not a timing.
        startStop.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(startStop, "Smart start/stop timing");
        foreach (var (id, name) in new[] { ("immediate", "At once"), ("delayed", "Delayed") }) startStop.Items.Add(new Choice(id, name));
        startStop.SelectedIndex = 0;
        startStop.SelectionChanged += (_, _) => { if (!filling && startStopOn.IsChecked == true && startStop.SelectedItem is Choice c) startStopAction = Send(new { smart_start_stop = c.Id }); };
        startStopOn.ToolTip = "The cooler's own setting: it stops by itself after the PC shuts down. Off keeps it running";
        startStopOn.Click += (_, _) =>
        {
            startStopRow.Visibility = startStopOn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            startStopAction = Send(new { smart_start_stop = startStopOn.IsChecked == true && startStop.SelectedItem is Choice c ? c.Id : "off" });
        };
        lower.Children.Add(device);
        lower.Children.Add(fnqRows);
        lower.Children.Add(startStopOn);
        startStopRow = new Grid { Margin = new(0, 2, 0, 4), Visibility = Visibility.Collapsed, ToolTip = "When the cooler stops after the PC shuts down: at once, or after a delay" };
        startStopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        startStopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        startStopRow.Children.Add(new TextBlock { Text = "Stops", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) });
        Grid.SetColumn(startStop, 1);
        startStopRow.Children.Add(startStop);
        lower.Children.Add(startStopRow);
        flydigiState.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        AutomationProperties.SetName(flydigiState, "Space Station compatibility state");
        lower.Children.Add(flydigiState);
        flydigiUndo.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(flydigiUndo, "Put the earlier rules back");
        flydigiUndo.ToolTip = "The setting is off but some device entries still carry the access rule (an entry that could not be changed, or THRM set it); this puts their earlier rule back";
        flydigiUndo.Click += (_, _) => flydigiUndoing = Send(new { flydigi_compat = false });
        lower.Children.Add(flydigiUndo);
        deviceInfo.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(deviceInfo, "Device information");
        deviceInfo.ToolTip = "What the cooler reports about itself: firmware, identity, gear speeds and work state";
        deviceInfo.Click += (_, _) =>
        {
            bool show = devicePanel.Visibility != Visibility.Visible;
            devicePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) _ = LoadDeviceAsync(false);
        };
        deviceRefresh.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(deviceRefresh, "Refresh device information");
        deviceRefresh.ToolTip = "Reads everything from the cooler again";
        deviceRefresh.Click += (_, _) => _ = LoadDeviceAsync(true);
        deviceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        deviceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        devicePanel.Children.Add(deviceGrid);
        devicePanel.Children.Add(deviceRefresh);
        var deviceButtons = new WrapPanel();
        deviceButtons.Children.Add(deviceInfo);
        sensorsButton.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(sensorsButton, "Sensors");
        sensorsButton.ToolTip = "Which temperatures the curve follows and how often they are read";
        sensorsButton.Click += (_, _) => { sensorsPanel.Visibility = sensorsPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; sensorShape = null; FillSensors(); };
        deviceButtons.Children.Add(sensorsButton);
        schedulesButton.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(schedulesButton, "Schedules");
        schedulesButton.ToolTip = "Makes a curve active on chosen days and hours";
        schedulesButton.Click += (_, _) => { schedulesPanel.Visibility = schedulesPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; scheduleShape = null; FillSchedule(); };
        deviceButtons.Children.Add(schedulesButton);
        shareButton.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(shareButton, "Share curves");
        shareButton.ToolTip = "Every saved curve as a code to paste elsewhere, and imports a pasted code (THRM's codes too)";
        shareButton.Click += (_, _) => sharePanel.Visibility = sharePanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        deviceButtons.Children.Add(shareButton);
        lower.Children.Add(deviceButtons);
        lower.Children.Add(devicePanel);
        BuildSensors();
        lower.Children.Add(sensorsPanel);
        BuildSchedule();
        lower.Children.Add(schedulesPanel);
        BuildShare();
        lower.Children.Add(sharePanel);
        if (settingsPage) { SetRow(lower, 4); lower.IsEnabled = false; Children.Add(lower); }

        ShowMode("curve");
        timer.Tick += (_, _) => _ = RefreshAsync();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { timer.Start(); _ = RefreshAsync(); }
            else timer.Stop();
        };
    }

    void ShowMode(string id)
    {
        mode = id;
        for (int i = 0; i < modeButtons.Length; i++) modeButtons[i].Tag = ModeTabs[i].Id == id ? "on" : null;
        body.Content = id switch { "gear" => gearPanel, "fixed" => fixedPanel, _ => curvePanel };
        RowDefinitions[3].Height = id == "curve" ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
    }

    void Buttons()
    {
        var cfg = info?.Config;
        save.IsEnabled = revert.IsEnabled = dirty;
        deleteCurve.Visibility = cfg?.Profiles.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        newCurve.IsEnabled = cfg?.Profiles.Length < 16;
        renameCurve.IsEnabled = resetCurve.IsEnabled = cfg?.Active != null;
    }
}
