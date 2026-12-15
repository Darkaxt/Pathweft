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
#if DEBUG
    internal StackPanel ThermalsRowsForVerification => ThermalsRows;
    internal CheckBox LaptopCheckForVerification => ThermalsRows.Children.OfType<CheckBox>().FirstOrDefault(b => b.Content as string == "Laptop fans follow the cooler (Lenovo laptops)");
    internal CheckBox CoolerCheckForVerification => ThermalsRows.Children.OfType<CheckBox>().FirstOrDefault(b => b.Content as string == "Control the cooler fan and lights (Flydigi BS2 and BS3)");
#endif

    internal void SelectThermals() => SettingsCategories.SelectedItem = SettingsCategories.Items.Cast<ListBoxItem>().Single(item => ReferenceEquals(item.Tag, ThermalsCard));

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
        var reset = new Button { Content = "Reset position", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 4, 0, 4), IsEnabled = v.OffsetFromRight != null, ToolTip = "Back beside the notification area" };
        reset.SetResourceReference(StyleProperty, "Ghost");
        reset.Click += (_, _) => { SaveThermals("offset", null); reset.IsEnabled = false; };
        ThermalsRows.Children.Add(reset);

        ThermalsHeading("Colours");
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
            "A Pathweft icon in the notification area that tells you when the CPU or GPU stays hot, and about new stability events.");
        ThermalsCheck("CPU stays hot", "alertcpu", v.AlertCpu);
        ThermalsChoice("CPU alert at", "alertcputemp", v.AlertCpuTemp, Enumerable.Range(50, 61).Select(n => (n + " °C", n)).ToArray());
        ThermalsCheck("GPU stays hot", "alertgpu", v.AlertGpu);
        ThermalsChoice("GPU alert at", "alertgputemp", v.AlertGpuTemp, Enumerable.Range(50, 61).Select(n => (n + " °C", n)).ToArray());
        ThermalsChoice("For at least", "alertseconds", v.AlertSeconds, new[] { 5, 10, 15, 30, 60, 120, 300 }.Select(n => (n < 60 ? n + " seconds" : n / 60 + (n == 60 ? " minute" : " minutes"), n)).ToArray());
        ThermalsCheck("Stability events (hardware errors, crashes, unexpected shutdowns)", "alertstability", v.AlertStability);

        // THERM-20: the cooler control lives in the hardware service (cooler.json), not in thermals.txt.
        ThermalsHeading("Cooler");
        var cooler = new CheckBox { Content = "Control the cooler fan and lights (Flydigi BS2 and BS3)", Margin = new Thickness(0, 3, 0, 3), IsEnabled = false,
            ToolTip = "Pathweft's hardware service drives the cooler with your fan curve, gear or fixed speed, and its lights. Close THRM first; the Cooling tab on the Thermals page has the details." };
        var coolerState = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        System.Windows.Automation.AutomationProperties.SetName(coolerState, "Cooler state");
        var import = new Button { Content = "Import THRM settings", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 4, 0, 4), IsEnabled = false,
            ToolTip = "Reads THRM's curves, learned adjustments, gears, lights and options; control stays on or off as it is" };
        import.SetResourceReference(StyleProperty, "Ghost");
        void State(string text, string tone) { coolerState.Children.Clear(); if (text != null) coolerState.Children.Add(PerformanceDetailBar.Chip(text, tone)); }
        cooler.Click += async (_, _) =>
        {
            bool on = cooler.IsChecked == true;
            cooler.IsEnabled = false;
            try
            {
                var answer = await CoolerClient.SetAsync(new { enabled = on }, CancellationToken.None);
                if (answer == null) { cooler.IsChecked = !on; State(HardwareClient.Shared.LastError ?? "The hardware service is not running", "RiskHigh"); }
                else State(on ? "Pathweft controls the cooler" : "Cooler control is off", on ? "NetworkAllowed" : "Muted");
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.IO.IOException)
            {
                cooler.IsChecked = !on; State(ex.Message, "RiskHigh");
            }
            finally { cooler.IsEnabled = true; }
        };
        import.Click += async (_, _) =>
        {
            import.IsEnabled = false;
            try
            {
                string text = await System.IO.File.ReadAllTextAsync(CoolerClient.ThrmConfigPath);
                var answer = await CoolerClient.ImportAsync(text, CancellationToken.None);
                State(answer == null ? HardwareClient.Shared.LastError ?? "The hardware service is not running" : "THRM settings imported", answer == null ? "RiskHigh" : "NetworkAllowed");
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.IO.IOException or UnauthorizedAccessException)
            {
                State(ex.Message, "RiskHigh");
            }
            finally { import.IsEnabled = true; }
        };
        // THERM-24: a Lenovo laptop's own fans follow the cooler; shown only when the service finds the firmware interface.
        var laptop = new CheckBox { Content = "Laptop fans follow the cooler (Lenovo laptops)", Margin = new Thickness(0, 3, 0, 3), Visibility = Visibility.Collapsed,
            ToolTip = "The laptop's own fans run at the same share of their top speed as the cooler, while the laptop is in its Custom power mode. Off puts the laptop's earlier fan table back." };
        laptop.Click += async (_, _) =>
        {
            bool on = laptop.IsChecked == true;
            laptop.IsEnabled = false;
            try
            {
                var answer = await CoolerClient.SetAsync(new { laptop_follow = on }, CancellationToken.None);
                if (answer == null) { laptop.IsChecked = !on; State(HardwareClient.Shared.LastError ?? "The hardware service is not running", "RiskHigh"); }
                else State(on ? "The laptop fans follow the cooler" : "The laptop fans run on their own table", on ? "NetworkAllowed" : "Muted");
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.IO.IOException)
            {
                laptop.IsChecked = !on; State(ex.Message, "RiskHigh");
            }
            finally { laptop.IsEnabled = true; }
        };
        ThermalsRows.Children.Add(cooler); ThermalsRows.Children.Add(laptop); ThermalsRows.Children.Add(coolerState); ThermalsRows.Children.Add(import);
        _ = LoadCooler(cooler, laptop, import, State);
        thermalsBuilding = false;
    }

    static async Task LoadCooler(CheckBox cooler, CheckBox laptop, Button import, Action<string, string> state)
    {
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (await CoolerClient.StatusAsync(cancel.Token) is not { } info) { state(HardwareClient.Shared.LastError ?? "The hardware service is not running", "Muted"); return; }
            cooler.IsChecked = info.Enabled; cooler.IsEnabled = import.IsEnabled = true;
            laptop.IsChecked = info.Config?.LaptopFollow == true;
            laptop.Visibility = info.Laptop?.Supported == true || laptop.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            state(CoolerClient.StateText(info.State) + (info.Model != null ? " · " + info.Model : ""), info.State switch { "connected" => "NetworkAllowed", "thrm_running" or "no_device" => "TransferWarn", _ => "Muted" });
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.IO.IOException)
        {
            state(ex.Message, "Muted");
        }
    }

    void ThermalsHeading(string text) => ThermalsRows.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, ThermalsRows.Children.Count == 0 ? 0 : 12, 0, 6) });

    void ThermalsCheck(string label, string name, bool on)
    {
        var box = new CheckBox { Content = label, IsChecked = on, Margin = new Thickness(0, 3, 0, 3) };
        box.Click += (_, _) => SaveThermals(name, box.IsChecked == true ? "1" : "0");
        ThermalsRows.Children.Add(box);
    }

    /// The readout and the alerts: the helper starts, restarts or ends with them (as the Start menu's switch does).
    void ThermalsHelperCheck(string label, string name, bool on, string tip)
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
    }

    void ThermalsChoice(string label, string name, int value, (string Text, int Value)[] options, bool configure = false)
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
            if (combo.SelectedItem is not StartMenuChoice c || !SaveThermals(name, c.Value.ToString(CultureInfo.InvariantCulture)) || !configure || thermalsBuilding) return;
            // the spike levels live in the hardware service (its config.json); thermals.txt keeps them for this page
            var v = ThermalsSettings.Read();
            _ = ConfigureSpikes(v.SpikeJump, v.SpikeHot);
        };
        Grid.SetColumn(combo, 1);
        row.Children.Add(combo);
        ThermalsRows.Children.Add(row);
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
