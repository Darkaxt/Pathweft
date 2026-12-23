using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FileExplorer.Thermals;

namespace FileExplorer;

// THERM-11 (docs/THERMALS.md): Settings, Thermals. The taskbar readout and its metrics, the warn and hot colours, the
// alerts and the stability notices; everything starts off. The values live in thermals.txt, which the Pathweft helper
// follows at once; turning the readout or the alerts on or off also starts or ends the helper (Agent.ApplyAsync).
public partial class SettingsWindow
{
    bool thermalsBuilding;
    // THERM-34: the cooler's settings (the Cooling tab's view in its settings layout) and its heading, which Cooler
    // settings on the Cooling tab scrolls to.
    CoolingView coolerView;
    TextBlock coolerHeading;
#if DEBUG
    internal StackPanel ThermalsRowsForVerification => ThermalsRows;
    internal CoolingView CoolerViewForVerification => coolerView;
    // Audit issue 114: the Cooler heading and the switch below it are inside the visible part of the page.
    internal bool CoolerInViewForVerification
    {
        get
        {
            if (coolerHeading is not { IsVisible: true } || coolerView?.EnableForVerification is not { IsVisible: true } enable) return false;
            double top = coolerHeading.TransformToAncestor(CategoryScroll).Transform(new Point()).Y;
            double bottom = enable.TransformToAncestor(CategoryScroll).Transform(new Point(0, enable.ActualHeight)).Y;
            return top >= -1 && bottom <= CategoryScroll.ViewportHeight + 1;
        }
    }
#endif

    internal void SelectThermals() => ShowPage(SettingsPage.Thermals);

    /// THERM-34: Cooler settings on the Cooling tab: Settings, Thermals, scrolled to Cooler. Audit issue 114: a window that
    /// has just opened shows its cards only after its first frame (Body), so the scroll waits until the heading is shown
    /// and laid out, then puts the heading at the top, the switch below it.
    internal void SelectCooler()
    {
        SelectThermals();
        var heading = coolerHeading;
        if (heading == null) return;
        void Scroll()
        {
            if (!heading.IsVisible || !ReferenceEquals(heading, coolerHeading)) return;
            UpdateLayout();
            double y = heading.TransformToAncestor(CategoryScroll).Transform(new Point()).Y;
            CategoryScroll.ScrollToVerticalOffset(Math.Max(0, CategoryScroll.VerticalOffset + y - 4));
        }
        if (heading.IsVisible) { _ = Dispatcher.InvokeAsync(Scroll, System.Windows.Threading.DispatcherPriority.Loaded); return; }
        DependencyPropertyChangedEventHandler shown = null;
        shown = (_, _) =>
        {
            if (!heading.IsVisible) return;
            heading.IsVisibleChanged -= shown;
            _ = Dispatcher.InvokeAsync(Scroll, System.Windows.Threading.DispatcherPriority.Loaded);
        };
        heading.IsVisibleChanged += shown;
    }

    void ShowThermalsPage()
    {
        thermalsBuilding = true;
        ThermalsRows.Children.Clear();
        var v = ThermalsSettings.Read();

        ThermalsHeading("Taskbar readout");
        ThermalsHelperCheck("Show CPU and GPU readings on the taskbar", "readout", v.Readout,
            "A small strip left of the notification area, from Pathweft's hardware service. Click it for the details, right-click for its menu; drag it to move it.");
        var metrics = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        System.Windows.Automation.AutomationProperties.SetName(metrics, "Readout values");
        foreach (var metric in ThermalsMetrics.All)
        {
            var box = new CheckBox { Content = metric.Name, IsChecked = v.Metrics.Contains(metric.Id), Margin = new Thickness(0, 3, 16, 3), MinWidth = 190 };
            box.Click += (_, _) =>
            {
                var chosen = metrics.Children.OfType<CheckBox>().Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToArray();
                // at least one value: the last one can't be cleared
                if (chosen.Length == 0) { box.IsChecked = true; return; }
                SaveThermals("metrics", string.Join(",", chosen));
            };
            box.Tag = metric.Id;
            metrics.Children.Add(box);
        }
        ThermalsRows.Children.Add(metrics);
        ThermalsChoice("Text size", "fontsize", v.FontSize, Enumerable.Range(9, 8).Select(n => (n + " px", n)).ToArray());
        // OSD-02: one dropdown sets Celsius or Fahrenheit for the display and the taskbar readout (display only).
        var unitRow = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        unitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        unitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        unitRow.Children.Add(new TextBlock { Text = "Temperature unit", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var unitBox = new ComboBox();
        unitBox.SetResourceReference(StyleProperty, "PreviewClipCombo");
        System.Windows.Automation.AutomationProperties.SetName(unitBox, "Temperature unit");
        unitBox.Items.Add(new ComboBoxItem { Content = "Celsius (°C)", Tag = "c" });
        unitBox.Items.Add(new ComboBoxItem { Content = "Fahrenheit (°F)", Tag = "f" });
        unitBox.SelectedIndex = v.Fahrenheit ? 1 : 0;
        unitBox.SelectionChanged += (_, _) =>
        {
            if (thermalsBuilding || unitBox.SelectedItem is not ComboBoxItem { Tag: string u }) return;
            SaveThermals(ThermalsSettings.TempUnitKey, u);
        };
        Grid.SetColumn(unitBox, 1);
        unitRow.Children.Add(unitBox);
        ThermalsRows.Children.Add(unitRow);

        var reset = new Button { Content = "Reset position", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 4, 0, 4), IsEnabled = v.OffsetFromRight != null, ToolTip = "Back beside the notification area" };
        reset.SetResourceReference(StyleProperty, "Ghost");
        reset.Click += (_, _) => { SaveThermals("offset", null); reset.IsEnabled = false; };
        ThermalsRows.Children.Add(reset);

        ThermalsHeading("On-screen display");
        ThermalsRows.Children.Add(Overlay.OsdPage.Build());

        ThermalsHeading("Temperature colours");
        var temps = Enumerable.Range(40, 71).Select(n => (n + " °C", n)).ToArray();
        ThermalsChoice("CPU warm from", "cpuwarn", v.CpuWarn, temps);
        ThermalsChoice("CPU hot from", "cpuhot", v.CpuHot, temps);
        ThermalsChoice("GPU warm from", "gpuwarn", v.GpuWarn, temps);
        ThermalsChoice("GPU hot from", "gpuhot", v.GpuHot, temps);

        ThermalsHeading("Spike log");
        ThermalsChoice("A jump of", "spikejump", v.SpikeJump, Enumerable.Range(3, 38).Select(n => (n + " °C in 5 s", n)).ToArray(), configure: true);
        ThermalsChoice("Or a CPU at", "spikehot", v.SpikeHot, Enumerable.Range(50, 61).Select(n => (n + " °C", n)).ToArray(), configure: true);
        var log = new Button { Content = "Open the spike log", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 4, 0, 4), IsEnabled = System.IO.File.Exists(ThermalsHost.SpikeLogPath), ToolTip = "The hardware service writes each spike with the busiest processes" };
        log.SetResourceReference(StyleProperty, "Ghost");
        log.Click += (_, _) => { try { using var shown = System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{ThermalsHost.SpikeLogPath}\""); } catch (System.ComponentModel.Win32Exception) { } };
        ThermalsRows.Children.Add(log);

        ThermalsHeading("Alerts");
        ThermalsHelperCheck("Alerts in the notification area", "alerts", v.Alerts,
            "A notice when the CPU or GPU stays hot, on new stability events, and when a drive's media error count rises.");
        ThermalsCheck("CPU stays hot", "alertcpu", v.AlertCpu);
        ThermalsChoice("CPU alert at", "alertcputemp", v.AlertCpuTemp, Enumerable.Range(50, 61).Select(n => (n + " °C", n)).ToArray());
        ThermalsCheck("GPU stays hot", "alertgpu", v.AlertGpu);
        ThermalsChoice("GPU alert at", "alertgputemp", v.AlertGpuTemp, Enumerable.Range(50, 61).Select(n => (n + " °C", n)).ToArray());
        ThermalsChoice("For at least", "alertseconds", v.AlertSeconds, new[] { 5, 10, 15, 30, 60, 120, 300 }.Select(n => (n < 60 ? n + " seconds" : n / 60 + (n == 60 ? " minute" : " minutes"), n)).ToArray());
        ThermalsCheck("Stability events (hardware errors, crashes, unexpected shutdowns)", "alertstability", v.AlertStability);
        ThermalsCheck("A drive's media error count rises", "alertdrives", v.AlertDrives);

        // THERM-43 (THRM's hotkeys): run by Pathweft's helper, so turning them on starts it.
        ThermalsHeading("Cooler hotkeys");
        ThermalsHelperCheck("Cooler hotkeys", "coolerhotkeys", v.CoolerHotkeys,
            "Shortcuts that work in every program while Pathweft controls a connected cooler: the next gear (each gear keeps its level), automatic control on or off, and the next curve.");
        ThermalsShortcut("Next gear", ThermalsHotkeyGearKey, v.HotkeyGear, FileExplorer.Thermals.CoolerHotkeys.GearDefault);
        ThermalsShortcut("Automatic control on or off", ThermalsHotkeyAutoKey, v.HotkeyAuto, FileExplorer.Thermals.CoolerHotkeys.AutoDefault);
        ThermalsShortcut("Next curve", ThermalsHotkeyCurveKey, v.HotkeyCurve, FileExplorer.Thermals.CoolerHotkeys.CurveDefault);

        // QUICK-01: the quick controls panel's optional shortcut.
        var qc = FileExplorer.Thermals.QuickControlsConfig.Read();
        ThermalsHeading("Quick controls");
        ThermalsHelperCheck("Quick controls hotkey", FileExplorer.Thermals.QuickControlsConfig.HotkeyOnKey, qc.HotkeyEnabled,
            "A shortcut that opens the quick controls panel from any program.");
        ThermalsShortcut("Open quick controls", FileExplorer.Thermals.QuickControlsConfig.HotkeyKey, qc.Hotkey, FileExplorer.Thermals.QuickControlsConfig.HotkeyDefault);

        AddRtssSettings(v);
        var hwinfo = ThermalsHelperCheck("Sensors for HWiNFO", ThermalsSettings.HwinfoKey, v.Hwinfo,
            "Fan speeds and the battery's temperature as custom sensors in HWiNFO64, while it is installed");
        // The helper removes them itself; this is for a helper that is not running.
        hwinfo.Unchecked += (_, _) => new FileExplorer.Thermals.HwinfoPublisher().Clear();

        // THERM-20: the cooler control lives in the hardware service (cooler.json), not in thermals.txt.
        coolerHeading = ThermalsHeading("Cooler");
        // THERM-34: the switch, Import THRM settings, the cooler's state, the lights, the cooler options (Laptop fans follow
        // the cooler among them), Sensors, Schedules, Share curves and Device information: the Cooling tab's view in its
        // settings layout. Audit issue 113: the switch and the state are the view's own, so the view's poll keeps them
        // current while the Cooling tab (or an agent) changes them.
        coolerView = new CoolingView(settingsPage: true);
        ThermalsRows.Children.Add(coolerView);
        var debugMode = new CheckBox
        {
            Content = "Debug mode",
            Margin = new Thickness(0, 6, 0, 3),
            ToolTip = "Logs verbosely in the hardware service and keeps the last 100 HID frames of the current cooler connection for the Debug panel under Device information. Off by default.",
        };
        System.Windows.Automation.AutomationProperties.SetName(debugMode, "Debug mode");
        debugMode.Click += async (_, _) =>
        {
            bool on = debugMode.IsChecked == true;
            debugMode.IsEnabled = false;
            try
            {
                using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await CoolerClient.SetAsync(new { debug_mode = on }, cancel.Token);
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.IO.IOException)
            {
                debugMode.IsChecked = !on;
                MessageBox.Show(this, ex.Message, "Couldn't change Debug mode");
            }
            finally { debugMode.IsEnabled = true; }
        };
        _ = LoadDebugModeAsync(debugMode);
        ThermalsRows.Children.Add(debugMode);
        thermalsBuilding = false;
    }

    static async Task LoadDebugModeAsync(CheckBox box)
    {
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var status = await CoolerClient.StatusAsync(cancel.Token);
            if (status?.Config != null) box.IsChecked = status.Config.DebugMode;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.IO.IOException) { }
    }

    const string ThermalsHotkeyGearKey = FileExplorer.Thermals.CoolerHotkeys.GearKey, ThermalsHotkeyAutoKey = FileExplorer.Thermals.CoolerHotkeys.AutoKey,
        ThermalsHotkeyCurveKey = FileExplorer.Thermals.CoolerHotkeys.CurveKey;

    /// THERM-43: a shortcut box (label left, 160 px box right): press the combination; Backspace puts the default back.
    void ThermalsShortcut(string label, string name, string value, string fallback)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var box = new TextBox { Text = value, IsReadOnly = true, IsReadOnlyCaretVisible = false, VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "Press the shortcut: Ctrl, Alt or Win with a key. Backspace puts " + fallback + " back" };
        box.Styled();
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        box.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            if (key is System.Windows.Input.Key.Tab) { e.Handled = false; return; }
            string text = key == System.Windows.Input.Key.Back ? fallback
                : FileExplorer.Thermals.CoolerHotkeys.Format(System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control),
                    System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Alt), System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift),
                    System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Windows), (System.Windows.Forms.Keys)System.Windows.Input.KeyInterop.VirtualKeyFromKey(key));
            if (text == null || text == box.Text) return;
            if (SaveThermals(name, text)) box.Text = text;
        };
        Grid.SetColumn(box, 1);
        row.Children.Add(box);
        ThermalsRows.Children.Add(row);
    }

    TextBlock ThermalsHeading(string text)
    {
        var heading = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, ThermalsRows.Children.Count == 0 ? 0 : 12, 0, 6) };
        ThermalsRows.Children.Add(heading);
        return heading;
    }

    void ThermalsCheck(string label, string name, bool on)
    {
        var box = new CheckBox { Content = label, IsChecked = on, Margin = new Thickness(0, 3, 0, 3) };
        box.Click += (_, _) => SaveThermals(name, box.IsChecked == true ? "1" : "0");
        ThermalsRows.Children.Add(box);
    }

    /// The readout and the alerts: the helper starts, restarts or ends with them (as the Start menu's switch does).
    void AddRtssSettings(ThermalsSettings.Values v)
    {
        var toggle = ThermalsHelperCheck("RTSS on-screen display", "rtss", v.Rtss,
            "Show the cooler fan speed in RivaTuner Statistics Server");
        // PC-19: show RTSS status note under the switch (hidden when null) and check again at once on toggle.
        var rtssNote = new TextBlock { FontSize = 11, Margin = new Thickness(0, 0, 0, 4), Visibility = Visibility.Collapsed };
        rtssNote.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        ThermalsRows.Children.Add(rtssNote);
        var rows = new StackPanel();
        var coordinates = new StackPanel();
        ThermalsChoice("RTSS refresh rate", "rtssinterval", v.RtssInterval,
            [("250 ms", 250), ("500 ms", 500), ("1000 ms", 1000), ("2000 ms", 2000)], parent: rows);
        ThermalsChoice("RTSS position", "rtsscustom", v.RtssCustom ? 1 : 0,
            [("Default", 0), ("Custom", 1)], parent: rows, saved: n => ShowCoordinates(n == 1));
        var x = Axis("X", "rtssx", v.RtssX);
        var y = Axis("Y", "rtssy", v.RtssY);
        var reset = new Button { Content = "Reset position", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 4) };
        reset.SetResourceReference(StyleProperty, "Ghost");
        reset.Click += (_, _) =>
        {
            try { ThermalsSettings.Set(("rtssx", "0"), ("rtssy", "0")); x.Text = y.Text = "0"; }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            { MessageBox.Show(this, ex.Message, "Couldn't save the thermals settings"); }
        };
        coordinates.Children.Add(reset);
        rows.Children.Add(coordinates);
        ThermalsRows.Children.Add(rows);
        ShowCoordinates(v.RtssCustom);
        ShowRows();
        toggle.Checked += (_, _) => { Thermals.ThermalsHost.Current?.RefreshRtss(); ShowRows(); };
        toggle.Unchecked += (_, _) => { Thermals.ThermalsHost.Current?.RefreshRtss(); ShowRows(); };

        void ShowRows()
        {
            rows.Visibility = toggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            string note = toggle.IsChecked == true ? Thermals.ThermalsHost.Current?.RtssStatusText : null;
            rtssNote.Text = note ?? "";
            rtssNote.Visibility = note != null ? Visibility.Visible : Visibility.Collapsed;
        }
        void ShowCoordinates(bool custom) => coordinates.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        TextBox Axis(string label, string key, int value)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var box = new TextBox { Text = value.ToString(CultureInfo.InvariantCulture), ToolTip = "-1000 to 1000" }.Styled();
            System.Windows.Automation.AutomationProperties.SetName(box, "RTSS " + label);
            Grid.SetColumn(box, 1);
            row.Children.Add(box);
            coordinates.Children.Add(row);
            box.LostKeyboardFocus += (_, _) => Save();
            box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Save(); } };
            return box;
            void Save()
            {
                var current = ThermalsSettings.Read();
                int previous = key == "rtssx" ? current.RtssX : current.RtssY;
                int next = int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? Math.Clamp(n, -1000, 1000) : previous;
                if (next != previous && !SaveThermals(key, next.ToString(CultureInfo.InvariantCulture))) next = previous;
                box.Text = next.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    CheckBox ThermalsHelperCheck(string label, string name, bool on, string tip)
    {
        var box = new CheckBox { Content = label, IsChecked = on, Margin = new Thickness(0, 3, 0, 3), ToolTip = tip };
        box.Click += async (_, _) =>
        {
            bool now = box.IsChecked == true;
            if (!SaveThermals(name, now ? "1" : "0")) { box.IsChecked = !now; return; }
            if (Settings.Profile != null) return; // a test profile never registers the helper
            box.IsEnabled = false;
            try { await Agent.ApplyAsync(Environment.ProcessPath); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                SaveThermals(name, now ? "0" : "1"); box.IsChecked = !now;
                MessageBox.Show(this, ex.Message, "Couldn't change the thermals readout");
            }
            finally { box.IsEnabled = true; }
        };
        ThermalsRows.Children.Add(box);
        return box;
    }

    void ThermalsChoice(string label, string name, int value, (string Text, int Value)[] options, bool configure = false, StackPanel parent = null, Action<int> saved = null)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var combo = new ComboBox { DisplayMemberPath = "Text" };
        combo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        System.Windows.Automation.AutomationProperties.SetName(combo, label);
        foreach (var o in options) combo.Items.Add(new StartMenuChoice(o.Text, o.Value));
        combo.SelectedItem = combo.Items.Cast<StartMenuChoice>().FirstOrDefault(c => c.Value == value) ?? combo.Items[0];
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is not StartMenuChoice c || !SaveThermals(name, c.Value.ToString(CultureInfo.InvariantCulture))) return;
            saved?.Invoke(c.Value);
            if (!configure || thermalsBuilding) return;
            // the spike levels live in the hardware service (its config.json); thermals.txt keeps them for this page
            var v = ThermalsSettings.Read();
            _ = ConfigureSpikes(v.SpikeJump, v.SpikeHot);
        };
        Grid.SetColumn(combo, 1);
        row.Children.Add(combo);
        (parent ?? ThermalsRows).Children.Add(row);
    }

    static async Task ConfigureSpikes(int jump, int hot)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { await HardwareClient.ConfigureAsync(jump, hot, cancel.Token); }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or OperationCanceledException) { }
    }

    bool SaveThermals(string name, string value)
    {
        if (thermalsBuilding) return true;
        try { ThermalsSettings.Set(name, value); return true; }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "Couldn't save the thermals settings");
            return false;
        }
    }
}
