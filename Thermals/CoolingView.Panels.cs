using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer.Thermals;

// THERM-31 and THERM-32: the Sensors, Schedules and Share panels and Device information (split from CoolingView.cs, audit issue 145).
internal sealed partial class CoolingView
{
    internal sealed record Choice(string Id, string Name);

    /// THERM-31: CPU sensors (several are averaged; none is the CPU package), the graphics card and its sensor, Read the
    /// graphics card, the update interval, smoothing and the spike filter.
    void BuildSensors()
    {
        AutomationProperties.SetName(cpuSensorRows, "CPU sensors");
        sensorsPanel.Children.Add(Label("CPU sensors the curve follows"));
        sensorsPanel.Children.Add(cpuSensorRows);
        var gpuRow = new WrapPanel();
        gpuCard.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(gpuCard, "Graphics card");
        gpuCard.ToolTip = "The graphics card whose temperatures Pathweft reads";
        gpuCard.SelectionChanged += (_, _) => { if (!filling && gpuCard.SelectedItem is Choice c) _ = Send(new { gpu_device = c.Id }); };
        gpuSensor.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(gpuSensor, "Graphics card sensor");
        gpuSensor.ToolTip = "The graphics card temperature the curve follows";
        gpuSensor.SelectionChanged += (_, _) => { if (!filling && gpuSensor.SelectedItem is Choice c) _ = Send(new { gpu_sensor = c.Id }); };
        AutomationProperties.SetName(readGpu, "Read the graphics card");
        readGpu.ToolTip = "Off: the graphics card is not read at all, so a sleeping laptop graphics card stays asleep; the curve then follows the CPU";
        readGpu.Click += (_, _) => _ = Send(new { read_gpu = readGpu.IsChecked == true });
        gpuRow.Children.Add(gpuCard); gpuRow.Children.Add(gpuSensor); gpuRow.Children.Add(readGpu);
        sensorsPanel.Children.Add(gpuRow);
        var sampling = new WrapPanel();
        updateEvery.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(updateEvery, "Update interval");
        updateEvery.ToolTip = "How often the curve decides the fan speed";
        for (int n = 1; n <= 10; n++) updateEvery.Items.Add(new Choice(n.ToString(CultureInfo.InvariantCulture), $"Every {n} s"));
        updateEvery.SelectionChanged += (_, _) => { if (!filling && updateEvery.SelectedItem is Choice c) _ = Send(new { update_seconds = int.Parse(c.Id, CultureInfo.InvariantCulture) }); };
        smoothing.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(smoothing, "Smoothing");
        smoothing.ToolTip = "How many readings the curve's temperature averages over";
        for (int n = 1; n <= 20; n++) smoothing.Items.Add(new Choice(n.ToString(CultureInfo.InvariantCulture), n == 1 ? "No smoothing" : $"Average of {n} readings"));
        smoothing.SelectionChanged += (_, _) => { if (!filling && smoothing.SelectedItem is Choice c) _ = Send(new { samples = int.Parse(c.Id, CultureInfo.InvariantCulture) }); };
        AutomationProperties.SetName(filterSpikes, "Ignore short spikes");
        filterSpikes.ToolTip = "A single jump in temperature that falls back at once does not move the fan";
        filterSpikes.Click += (_, _) => _ = Send(new { filter_spikes = filterSpikes.IsChecked == true });
        sampling.Children.Add(updateEvery); sampling.Children.Add(smoothing); sampling.Children.Add(filterSpikes);
        sensorsPanel.Children.Add(sampling);
    }

    /// Puts the sensor lists and settings into the Sensors panel; the rows are rebuilt only when the sensors or settings change.
    void FillSensors()
    {
        var cfg = info?.Config;
        var sensors = info?.Sensors;
        if (cfg == null || sensors == null || sensorsPanel.Visibility != Visibility.Visible) return;
        string shape = string.Join("|", sensors.Cpu.Select(s => s.Key)) + "#" + string.Join("|", sensors.Gpu.Select(s => s.Key)) + "#"
            + string.Join("|", sensors.Gpus.Select(g => g.Key)) + "#" + cfg.Raw.GetRawText();
        foreach (var (key, name, temp) in sensors.Cpu)
            if (cpuChecks.TryGetValue(key, out var box)) box.Content = $"{name}  {temp}°C";
        if (shape == sensorShape) return;
        sensorShape = shape;
        filling = true;
        try
        {
            cpuSensorRows.Children.Clear();
            cpuChecks.Clear();
            foreach (var (key, name, temp) in sensors.Cpu)
            {
                var box = new CheckBox { Content = $"{name}  {temp}°C", Margin = new(0, 3, 16, 3), IsChecked = cfg.CpuSensors.Contains(key, StringComparer.OrdinalIgnoreCase) };
                AutomationProperties.SetName(box, name);
                box.ToolTip = "Checked sensors are averaged; with none checked the curve follows the CPU package";
                box.Click += (_, _) => _ = Send(new { cpu_sensors = cpuChecks.Where(c => c.Value.IsChecked == true).Select(c => c.Key).ToArray() });
                cpuChecks[key] = box;
                cpuSensorRows.Children.Add(box);
            }
            gpuCard.Items.Clear();
            gpuCard.Items.Add(new Choice("auto", "Graphics card: automatic"));
            foreach (var (key, name) in sensors.Gpus) gpuCard.Items.Add(new Choice(key, name));
            gpuCard.SelectedItem = gpuCard.Items.Cast<Choice>().FirstOrDefault(c => c.Id.Equals(cfg.GpuDevice ?? "auto", StringComparison.OrdinalIgnoreCase)) ?? gpuCard.Items[0];
            gpuSensor.Items.Clear();
            gpuSensor.Items.Add(new Choice("auto", "GPU core"));
            foreach (var (key, name, _) in sensors.Gpu) gpuSensor.Items.Add(new Choice(key, name));
            if (cfg.GpuSensor != null && gpuSensor.Items.Cast<Choice>().All(c => !c.Id.Equals(cfg.GpuSensor, StringComparison.OrdinalIgnoreCase)))
                gpuSensor.Items.Add(new Choice(cfg.GpuSensor, cfg.GpuSensor[(cfg.GpuSensor.LastIndexOf('/') + 1)..]));
            gpuSensor.SelectedItem = gpuSensor.Items.Cast<Choice>().FirstOrDefault(c => c.Id.Equals(cfg.GpuSensor ?? "auto", StringComparison.OrdinalIgnoreCase));
            gpuCard.IsEnabled = gpuSensor.IsEnabled = cfg.ReadGpu;
            readGpu.IsChecked = cfg.ReadGpu;
            updateEvery.SelectedItem = updateEvery.Items.Cast<Choice>().FirstOrDefault(c => c.Id == cfg.UpdateSeconds.ToString(CultureInfo.InvariantCulture));
            smoothing.SelectedItem = smoothing.Items.Cast<Choice>().FirstOrDefault(c => c.Id == cfg.Samples.ToString(CultureInfo.InvariantCulture));
            filterSpikes.IsChecked = cfg.FilterSpikes;
        }
        finally { filling = false; }
    }

    /// One schedule rule's controls; the rule's id stays so the service keeps it.
    sealed record ScheduleRow(string Id, CheckBox On, TextBox Name, CheckBox[] Days, TextBox Start, TextBox End, ComboBox Curve);
    static readonly string[] DayNames = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    /// THERM-32: the schedule's switch, one row per period (on, name, days, start, end, curve, Remove) and Add period.
    void BuildSchedule()
    {
        schedulesPanel.Children.Add(Label("Schedules"));
        AutomationProperties.SetName(scheduleOn, "Switch curves on a schedule");
        scheduleOn.ToolTip = "While a period matches the day and time, its curve becomes the active one (the first matching period wins); outside every period the active curve stays as it is";
        scheduleOn.Click += (_, _) => SendSchedule();
        schedulesPanel.Children.Add(scheduleOn);
        schedulesPanel.Children.Add(scheduleRows);
        addRule.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(addRule, "Add period");
        addRule.ToolTip = "A new period, every day from 22:00 to 07:00, with the active curve";
        addRule.Click += (_, _) =>
        {
            var current = Collect();
            SendSchedule(current with { Rules = [.. current.Rules, new CoolerScheduleRule(null, "", true, [0, 1, 2, 3, 4, 5, 6], "22:00", "07:00", info?.Config?.ActiveProfile)] });
        };
        schedulesPanel.Children.Add(addRule);
    }

    /// Rebuilds the period rows when the schedule or the curves changed in the service, unless one of them is being edited.
    void FillSchedule()
    {
        var cfg = info?.Config;
        if (cfg == null || schedulesPanel.Visibility != Visibility.Visible || schedulesPanel.IsKeyboardFocusWithin && scheduleShape != null) return;
        var schedule = cfg.Schedule;
        string shape = System.Text.Json.JsonSerializer.Serialize(schedule.Request()) + "#" + string.Join("|", cfg.Profiles.Select(p => p.Id + "=" + p.Name));
        if (shape == scheduleShape) return;
        scheduleShape = shape;
        filling = true;
        try
        {
            scheduleOn.IsChecked = schedule.Enabled;
            scheduleRows.Children.Clear();
            rules.Clear();
            foreach (var rule in schedule.Rules)
            {
                var line = new WrapPanel { Margin = new(0, 0, 0, 2) };
                var on = new CheckBox { IsChecked = rule.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 6), ToolTip = "This period is on" };
                AutomationProperties.SetName(on, rule.Name + " on");
                on.Click += (_, _) => SendSchedule();
                line.Children.Add(on);
                var name = new TextBox { Text = rule.Name, Width = 120, Margin = new(0, 0, 8, 6), VerticalAlignment = VerticalAlignment.Center, MaxLength = 32 }.Styled();
                AutomationProperties.SetName(name, "Period name");
                line.Children.Add(name);
                var days = DayNames.Select((d, i) =>
                {
                    var box = new CheckBox { Content = d, IsChecked = rule.Weekdays.Contains(i), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 6, 6) };
                    AutomationProperties.SetName(box, rule.Name + " " + d);
                    box.Click += (_, _) => SendSchedule();
                    line.Children.Add(box);
                    return box;
                }).ToArray();
                TextBox Time(string text, string what)
                {
                    var box = new TextBox { Text = text, Width = 52, Margin = new(4, 0, 4, 6), VerticalAlignment = VerticalAlignment.Center, MaxLength = 5, ToolTip = what + " (HH:mm)" }.Styled(narrow: true);
                    AutomationProperties.SetName(box, rule.Name + " " + what.ToLowerInvariant());
                    return box;
                }
                var start = Time(rule.Start, "Start"); var end = Time(rule.End, "End");
                line.Children.Add(start);
                var dash = new TextBlock { Text = "–", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 0, 6) };
                dash.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
                line.Children.Add(dash);
                line.Children.Add(end);
                var curve = new ComboBox { MinWidth = 130, Margin = new(4, 0, 8, 6), DisplayMemberPath = "Name" };
                curve.SetResourceReference(StyleProperty, "PreviewClipCombo"); AutomationProperties.SetName(curve, rule.Name + " curve");
                foreach (var p in cfg.Profiles) curve.Items.Add(new Choice(p.Id, p.Name));
                curve.SelectedItem = curve.Items.Cast<Choice>().FirstOrDefault(c => c.Id == rule.Profile);
                curve.SelectionChanged += (_, _) => SendSchedule();
                line.Children.Add(curve);
                var remove = new Button { Content = "Remove", Margin = new(0, 0, 8, 6), VerticalAlignment = VerticalAlignment.Center };
                remove.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(remove, "Remove " + rule.Name);
                string id = rule.Id;
                remove.Click += (_, _) => { var current = Collect(); SendSchedule(current with { Rules = current.Rules.Where(x => x.Id != id).ToArray() }); };
                line.Children.Add(remove);
                foreach (var box in new[] { name, start, end })
                {
                    box.LostKeyboardFocus += (_, _) => SendSchedule();
                    box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; SendSchedule(); } };
                }
                rules.Add(new ScheduleRow(rule.Id, on, name, days, start, end, curve));
                scheduleRows.Children.Add(line);
            }
        }
        finally { filling = false; }
    }

    /// The schedule as the rows show it now.
    CoolerScheduleInfo Collect() => new(scheduleOn.IsChecked == true, rules.Select(x => new CoolerScheduleRule(
        x.Id, x.Name.Text.Trim(), x.On.IsChecked == true, x.Days.Select((d, i) => d.IsChecked == true ? i : -1).Where(i => i >= 0).ToArray(),
        x.Start.Text.Trim(), x.End.Text.Trim(), (x.Curve.SelectedItem as Choice)?.Id)).ToArray());

    /// Sends the schedule when it differs from the saved one; the service normalizes it as THRM does and the rows show the result.
    void SendSchedule(CoolerScheduleInfo schedule = null)
    {
        if (filling || info?.Config == null) return;
        schedule ??= Collect();
        if (System.Text.Json.JsonSerializer.Serialize(schedule.Request()) == System.Text.Json.JsonSerializer.Serialize(info.Config.Schedule.Request())) return;
        scheduleShape = null;
        _ = Send(new { schedule = schedule.Request() });
    }

    /// THERM-32: Show code fills the code of every saved curve with Copy; a pasted code is imported with Import code.
    void BuildShare()
    {
        sharePanel.Children.Add(Label("Share curves"));
        var top = new WrapPanel();
        foreach (var b in new[] { exportCode, copyCode, importCode }) { b.SetResourceReference(StyleProperty, "AuxiliaryAction"); AutomationProperties.SetName(b, (string)b.Content); }
        exportCode.ToolTip = "The code of every saved curve, which THRM and Pathweft import";
        exportCode.Click += async (_, _) =>
        {
            try
            {
                using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                string code = await CoolerClient.ExportCodeAsync(cancel.Token);
                if (code == null) { Show(HardwareClient.Shared.LastError ?? "The hardware service is not running", "RiskHigh"); return; }
                shareCode.Text = code;
                copyCode.IsEnabled = true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.IO.IOException) { Show(ex.Message, "RiskHigh"); }
        };
        copyCode.ToolTip = "Copies the code to the clipboard";
        copyCode.Click += (_, _) =>
        {
            try { Clipboard.SetText(shareCode.Text); Show("Code copied", "NetworkAllowed"); }
            catch (System.Runtime.InteropServices.ExternalException ex) { Show("The clipboard is busy: " + ex.Message, "RiskHigh"); }
        };
        top.Children.Add(exportCode); top.Children.Add(copyCode);
        sharePanel.Children.Add(top);
        AutomationProperties.SetName(shareCode, "Share code");
        sharePanel.Children.Add(shareCode);
        var bottom = new WrapPanel();
        AutomationProperties.SetName(pasteCode, "Code to import"); pasteCode.ToolTip = "Paste a code that starts with B2C1.";
        // A pasted code keeps every line (audit issue 95: the service ignores the line breaks); Enter typed imports.
        pasteCode.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; _ = ImportShared(); } };
        importCode.ToolTip = "Adds the code's curves (under new names when taken) and makes its active curve active";
        importCode.Click += (_, _) => _ = ImportShared();
        bottom.Children.Add(pasteCode); bottom.Children.Add(importCode);
        sharePanel.Children.Add(bottom);
        BuildMaintenance();
        BuildSensorMaintenance();
        BuildDebug();
        BuildFirmware();
    }

    async Task ImportShared()
    {
        string code = pasteCode.Text;
        if (await Ask(() => CoolerClient.ImportCodeAsync(code, CancellationToken.None))) { dirty = false; editedProfile = null; shownConfig = null; pasteCode.Clear(); shareCode.Clear(); copyCode.IsEnabled = false; }
        await RefreshAsync();
    }

    /// THERM-30: fills the Device information rows; refresh reads them from the cooler again.
    async Task LoadDeviceAsync(bool refresh)
    {
        CoolerDeviceDetails details = null;
        string failure = null;
        deviceRefresh.IsEnabled = false;
        deviceLoading = true;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            details = await CoolerClient.DeviceAsync(refresh, cancel.Token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { failure = ex.Message; }
        finally { deviceRefresh.IsEnabled = true; deviceLoading = false; }
        if (details != null) ApplyDeviceDetails(details);
        else
        {
            deviceGrid.Children.Clear();
            deviceGrid.RowDefinitions.Clear();
            deviceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = "Could not read", Margin = new(0, 1, 16, 1) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
            var value = new TextBlock { Text = failure ?? "The hardware service did not answer", Margin = new(0, 1, 0, 1), TextWrapping = TextWrapping.Wrap };
            value.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
            SetRow(label, 0); SetRow(value, 0); SetColumn(value, 1);
            deviceGrid.Children.Add(label); deviceGrid.Children.Add(value);
            deviceRows = ["Could not read: " + (failure ?? "The hardware service did not answer")];
        }
        _ = LoadDebugAsync();
        // The connection may have changed during the read: the status decides whether the panel stays.
        await RefreshAsync();
    }

    void ApplyDeviceDetails(CoolerDeviceDetails details)
    {
        var rows = new List<(string Label, string Value)>();
        rows.AddRange(details.Rows);
        if (details.ReadAt is DateTimeOffset at) rows.Add(("Read at", at.ToLocalTime().ToString("T", CultureInfo.CurrentCulture)));
        if (details.Unanswered.Length > 0) rows.Add(("Not answered", string.Join(", ", details.Unanswered)));
        deviceGrid.Children.Clear();
        deviceGrid.RowDefinitions.Clear();
        for (int i = 0; i < rows.Count; i++)
        {
            deviceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = rows[i].Label, Margin = new(0, 1, 16, 1) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
            var value = new TextBlock { Text = rows[i].Value, Margin = new(0, 1, 0, 1), TextWrapping = TextWrapping.Wrap };
            value.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
            SetRow(label, i); SetRow(value, i); SetColumn(value, 1);
            deviceGrid.Children.Add(label); deviceGrid.Children.Add(value);
        }
        deviceRows = rows.Select(r => r.Label + ": " + r.Value).ToArray();
    }

    TextBlock Label(string text)
    {
        var t = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new(0, 6, 0, 6) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        return t;
    }
}
