using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer.Thermals;

// The status poll and filling the controls from the service's settings (split from CoolingView.cs, audit issue 145).
internal sealed partial class CoolingView
{
    internal async Task RefreshAsync()
    {
        // Audit issue 80: no status poll queues behind a device read on the shared pipe (it could time out and hide the panel).
        if (busy || deviceLoading || !IsVisible && !ThermalsViewVerifying) return;
        busy = true;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            CoolerInfo now;
            try { now = await CoolerClient.StatusAsync(cancel.Token); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { now = null; }
            info = now;
            if (!settingsPage)
            {
                HardwareSnapshot snapshot = null;
                try { if (now != null) snapshot = await HardwareClient.SnapshotAsync(cancel.Token); }
                catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { }
                FillSensorWarning(snapshot?.SensorWarning == true, snapshot?.SensorWarningDetail);
            }
            ShowChips();
            Fill();
            FillSensors();
            FillSchedule();
        }
        finally { busy = false; }
    }

    static bool ThermalsViewVerifying =>
#if DEBUG
        ThermalsView.Verifying;
#else
        false;
#endif

    void ShowChips()
    {
        chips.Children.Clear();
        // THERM-34: the tab shows the curve's chips, the settings the lights, laptop fan and import chips; both show the
        // cooler's state and model (audit issue 113: the settings' switch has its state beside it).
        void Add(string text, string tone, string tip = null, bool setting = false, bool both = false)
        {
            if (!both && setting != settingsPage) return;
            var chip = PerformanceDetailBar.Chip(text, tone); if (tip != null) chip.ToolTip = tip; chips.Children.Add(chip);
        }
        void Setting(string text, string tone, string tip = null) => Add(text, tone, tip, setting: true);
        connection.Visibility = info is { Enabled: true, State: "connected" or "disconnected" or "no_device" or "unresponsive" } ? Visibility.Visible : Visibility.Collapsed;
        deviceInfo.Visibility = info?.State == "connected" ? Visibility.Visible : Visibility.Collapsed;
        if (info?.State != "connected") devicePanel.Visibility = Visibility.Collapsed;
        connection.Content = info?.State == "connected" ? "Disconnect" : "Connect";
        connection.ToolTip = info?.State == "connected" ? "Closes the cooler and leaves it as it is; Pathweft does not reconnect until you press Connect"
            : "Connects to the cooler now; if it fails, the reason shows below";
        FillRecovery();
        if (info == null) { flydigiCompat.Visibility = flydigiState.Visibility = flydigiUndo.Visibility = Visibility.Collapsed; Add("Hardware service not running", "RiskHigh", HardwareClient.Shared.LastError, both: true); return; }
        string tone = info.State switch { "connected" => "NetworkAllowed", "thrm_running" or "no_device" => "TransferWarn", "unresponsive" => "RiskHigh", _ => "Muted" };
        string stateTip = info.State == "thrm_running" ? "Close THRM: two programs must never drive the cooler at once"
            : info.State == "unresponsive" ? "The BS1 cooler did not respond over USB. Unplug and replug it." : null;
        Add(CoolerClient.StateText(info.State), tone, stateTip, both: true);
        if (info.Model != null) Add(info.Model, "Muted", info.Firmware != null ? "Firmware " + info.Firmware : null, both: true);
        if (info.TransportLabel != null) Add(info.TransportLabel, "Muted", null, both: true);
        string N(int v) => v.ToString("N0", CultureInfo.CurrentCulture);
        if (info.CurrentRpm is int rpm) Add("Fan " + N(rpm) + " RPM", "Accent");
        if (info.TargetRpm is int target && target != info.CurrentRpm) Add("Target " + N(target) + " RPM", "Accent", "The speed the cooler is heading for");
        if (info.ControlTemp is int temp) Add($"Curve at {temp}°C", "TransferWarn", "The temperature the curve follows, after smoothing");
        if (info.Config?.Mode == "curve" && info.ControlSource is { } followed) Add("Curve follows " + followed, "Muted", "Choose the sensors in Settings → Thermals → Cooler, Sensors");
        if (info.SensorError is { } sensorError) Add(sensorError, "RiskHigh", "Check the CPU sensors in Settings → Thermals → Cooler, Sensors");
        if (info.Realtime == false && info.Gear != null) Add("Gear " + CoolerClient.GearName(info.Gear), "Muted");
        if (info.LightBand is int band && info.Config?.Bands is { } b && band < b.Length) Setting($"Lights preset {b[band].Preset}", "Muted", $"From {b[band].MinTemp}°C");
        // S207: the cooler's ceiling on its power now, as THRM reads it from the status, when it is below 4,000 RPM.
        if (info.Connected && info.TopRpm is int top && top < 4000)
            Add($"Top {top:N0} RPM", "TransferWarn", info.IsBs1 ? "BS1 can reach up to 3,000 RPM in overclock mode."
                : info.Model is "BS2" or "BS3" ? "This cooler model tops out at 3,300 RPM"
                : $"On its power now the cooler reaches {top:N0} RPM; a USB-C PD charger of 27 W or more unlocks 4,000 RPM");
        if (info.Config?.LaptopFollow == true && info.Laptop is { } laptop)
        {
            string modeName = CoolerLaptopInfo.ModeName(laptop.PowerMode);
            switch (laptop.State)
            {
                case "following" when laptop.PerChip && laptop.Table is { Length: 10 } chipTable:
                    Setting($"Laptop fans by temperature, levels {chipTable.Min()}–{chipTable.Max()}", "Accent",
                        "Each step of the laptop's fan table, shared by both fans, gets the cooler curve's share of its top speed at the hotter of that step's CPU and GPU temperatures (fan table " + string.Join(", ", chipTable) + ")");
                    break;
                case "following": Setting("Laptop fans level " + laptop.Level + " of 10", "Accent", "The laptop's fan table follows the cooler's share of its top speed"); break;
                case "needs_custom": Setting("Laptop fans need Custom mode", "TransferWarn", "The laptop is in " + modeName + " mode; its fans follow the cooler only in Custom mode (Fn+Q or Lenovo's toolkit). Pathweft never changes the power mode"); break;
                case "unsupported": Setting("No Lenovo fan table", "Muted", "This PC has no Lenovo fan interface"); break;
                case "cooler_lost": Setting("Laptop fans on their own curve", "TransferWarn", "The cooler is not connected, so the laptop's own fan table is back and its fans follow the temperature; they follow the cooler again when it returns"); break;
                case "waiting": Setting("Laptop fans on their own curve", "Muted", "Waiting for the cooler's speed"); break;
                case "error": Setting("Laptop fans: " + laptop.Error, "RiskHigh"); break;
            }
            if (laptop.OtherWriter && laptop.State == "following")
                Setting("Lenovo toolkit also sets the fans", "TransferWarn", "Lenovo Legion Toolkit writes the same fan table on its own events; Pathweft puts its table back within seconds");
        }
        if (info.Config is { Mode: "curve", Learning: true, Active: { } learnedCurve })
        {
            int adjusted = learnedCurve.Offsets.Count(o => o != 0);
            string when = info.LearnedAt is { } la ? "; last change " + la.ToLocalTime().ToString("t", CultureInfo.CurrentCulture) : "";
            Add(adjusted > 0 ? $"Learned {adjusted} of {learnedCurve.Points.Length} points" : "Learning", "Accent",
                "The curve's speeds adjust when a temperature holds steady" + when);
        }
        // THERM-32: an unsaved edit of a curve the schedule has since replaced as the active one.
        if (dirty && editedProfile != null && editedProfile != info.Config?.ActiveProfile && info.Config?.Profiles.FirstOrDefault(p => p.Id == editedProfile) is { } edited)
            Add("Unsaved edit of " + edited.Name, "TransferWarn", "The schedule made " + (info.Config.Active?.Name ?? "another curve") + " active; Save curve saves the edit to " + edited.Name + ", Undo changes shows the active curve");
        // THERM-32 (THRM flydigicompat): Space Station can take the cooler while the compatibility setting is off.
        if (info.Flydigi is { ServiceRunning: true } && info.Config?.FlydigiCompat != true)
            Add("Flydigi Space Station is running", "TransferWarn", "Space Station can open the cooler and fight Pathweft for it; turn on Space Station compatibility in Settings → Thermals → Cooler, or close Space Station", both: true);
        flydigiCompat.Visibility = info.Flydigi?.Supported == true ? Visibility.Visible : Visibility.Collapsed;
        flydigiState.Visibility = flydigiCompat.Visibility;
        flydigiUndo.Visibility = info.Flydigi is { Supported: true, Applied: > 0 } && info.Config?.FlydigiCompat != true ? Visibility.Visible : Visibility.Collapsed;
        flydigiState.Text = info.Flydigi is { Supported: true } fd ? "Space Station compatibility: " + fd.StateText(info.Config?.FlydigiCompat == true) : "";
        if (info.Config?.Imported is { } at) Setting("THRM settings imported " + at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), "Muted");
        if (!string.IsNullOrEmpty(info.Error)) Add(info.Error, "RiskHigh", both: true);
        // PC-11: only when a choice is needed, show one row per unit with "Use this cooler".
        if (info.UnitChoiceNeeded && info.Units.Length > 0)
        {
            var picker = new StackPanel { Margin = new(0, 6, 0, 2) };
            var heading = new TextBlock
            {
                Text = info.Units.Length == 1 ? "Pathweft has not used this cooler, or this connection of it, before. Use it?" : "More than one cooler is connected. Choose which one Pathweft controls:",
                Margin = new(0, 0, 0, 4),
            };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
            picker.Children.Add(heading);
            foreach (var u in info.Units)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 2, 0, 2) };
                var label = new TextBlock { Text = $"{u.Model} ({(u.Transport == "ble" ? "Bluetooth" : "USB")})", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) };
                label.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
                var pick = new Button { Content = "Use this cooler", Padding = new(10, 3, 10, 3) };
                pick.SetResourceReference(StyleProperty, "AuxiliaryAction");
                AutomationProperties.SetName(pick, "Use this cooler: " + u.Model);
                string unitId = u.Id;
                pick.Click += async (_, _) =>
                {
                    pick.IsEnabled = false;
                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        if (await CoolerClient.SelectUnitAsync(unitId, cts.Token) is { } updated) { info = updated; ShowStatus(); Fill(); }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { Add(ex.Message, "RiskHigh", both: true); }
                    finally { pick.IsEnabled = true; }
                };
                row.Children.Add(label);
                row.Children.Add(pick);
                picker.Children.Add(row);
            }
            chips.Children.Add(picker);
        }
    }

    /// Puts the settings into the controls when they changed in the service (another window, an agent, an import);
    /// an edited, unsaved curve is kept.
    void Fill()
    {
        var cfg = info?.Config;
        FillFirmwareVisibility();
        foreach (UIElement child in Children) if (child != Children[0] && child != chips && child != recoveryRow) child.IsEnabled = cfg != null;
        if (settingsPage) FillLights(cfg);
        // Audit issue 115: in the settings layout the first row is the switch and Import, which need the service too.
        if (settingsPage) enable.IsEnabled = import.IsEnabled = cfg != null;
        if (cfg == null) { Buttons(); return; }
        int? liveTemp = info.ControlTemp;
        chart.SetLive(cfg.Mode == "curve" && liveTemp is int t ? (t, info.CommandedRpm ?? -1) : null);
        // THERM-40: update the learning running state on every status poll even when config is unchanged.
        string lState = cfg.Learning ? info.LearningState : null;
        learningStatus.Text = string.IsNullOrEmpty(lState) ? "" : char.ToUpperInvariant(lState[0]) + lState[1..];
        learningStatus.Visibility = string.IsNullOrEmpty(lState) ? Visibility.Collapsed : Visibility.Visible;
        string raw = cfg.Raw.GetRawText();
        if (raw == shownConfig) { Buttons(); return; }
        shownConfig = raw;
        filling = true;
        try
        {
            if (sending == 0) enable.IsChecked = cfg.Enabled;
            ShowMode(cfg.Mode);
            profile.Items.Clear();
            foreach (var p in cfg.Profiles) profile.Items.Add(p);
            // Audit issue 134: while a curve has unsaved points, the picker, the chart and the learned chips stay on that curve.
            var shown = dirty && cfg.Profiles.FirstOrDefault(p => p.Id == editedProfile) is { } draft ? draft : cfg.Active;
            profile.SelectedItem = shown;
            // One curve only: no picker (the owner: hide a dropdown with a single entry).
            profile.Visibility = cfg.Profiles.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (dirty && cfg.Profiles.All(p => p.Id != editedProfile)) { dirty = false; editedProfile = null; }
            if (!dirty && cfg.Active is { } active) chart.Set(active.Points, cfg.Learning ? active.Offsets : null);
            learning.IsChecked = cfg.Learning;
            string[] biasIds = ["balanced", "cooling", "quiet"];
            for (int i = 0; i < biasButtons.Length; i++) biasButtons[i].Tag = biasIds[i] == cfg.LearningBias ? "on" : null;
            biasPill.Visibility = cfg.Learning ? Visibility.Visible : Visibility.Collapsed;
            targetTemp.SelectedItem = targetTemp.Items.Cast<Choice>().FirstOrDefault(c => c.Id == cfg.TargetTemp.ToString(CultureInfo.InvariantCulture));
            // Forget learned clears the active curve's adjustments, so it shows only while the picker shows that curve.
            resetLearning.Visibility = shown?.Id == cfg.ActiveProfile && cfg.Active?.Offsets.Any(o => o != 0) == true ? Visibility.Visible : Visibility.Collapsed;
            shownProfile = shown;
            learnedChips.Children.Clear();
            if (cfg.Learning && shown is { } learnedCurve)
                for (int i = 0; i < learnedCurve.Points.Length && i < learnedCurve.Offsets.Length; i++)
                    if (learnedCurve.Offsets[i] != 0)
                        learnedChips.Children.Add(PerformanceDetailBar.Chip($"{learnedCurve.Points[i][0]}°C {(learnedCurve.Offsets[i] > 0 ? "+" : "−")}{Math.Abs(learnedCurve.Offsets[i]).ToString("N0", CultureInfo.CurrentCulture)} RPM",
                            learnedCurve.Offsets[i] > 0 ? "TransferWarn" : "Accent"));
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 3; c++)
                    if (!speedEdited[r][c] && !gearSpeeds[r][c].IsKeyboardFocusWithin)
                        gearSpeeds[r][c].Text = r < cfg.GearRpm.Length && c < cfg.GearRpm[r].Length ? cfg.GearRpm[r][c].ToString(CultureInfo.InvariantCulture) : "";
            string[] sourceIds = ["max", "cpu", "gpu"];
            for (int i = 0; i < sourceButtons.Length; i++) sourceButtons[i].Tag = sourceIds[i] == cfg.TempSource ? "on" : null;
            int maxGear = info.GearLimit ?? (info.Tier is int tier and > 0 ? tier switch { 1 => 2, 2 => 3, _ => 4 } : 4);
            for (int i = 0; i < gearButtons.Length; i++)
            {
                gearButtons[i].Tag = CoolerClient.Gears[i] == cfg.Gear ? "on" : null;
                gearButtons[i].IsEnabled = i < maxGear;
                int levelRpm = i < cfg.GearRpm.Length ? cfg.GearRpm[i][Math.Max(0, Array.IndexOf(CoolerClient.Levels, cfg.GearLevels.GetValueOrDefault(CoolerClient.Gears[i], "medium")))] : 0;
                gearButtons[i].ToolTip = i < maxGear ? $"{CoolerClient.GearNames[i]}: {levelRpm.ToString("N0", CultureInfo.CurrentCulture)} RPM" : "This cooler cannot select this gear";
            }
            int g = Math.Max(0, Array.IndexOf(CoolerClient.Gears, cfg.Gear));
            for (int i = 0; i < levelButtons.Length; i++)
            {
                levelButtons[i].Tag = CoolerClient.Levels[i] == cfg.Level ? "on" : null;
                levelButtons[i].ToolTip = g < cfg.GearRpm.Length && i < cfg.GearRpm[g].Length ? cfg.GearRpm[g][i].ToString("N0", CultureInfo.CurrentCulture) + " RPM" : null;
            }
            speed.Value = cfg.FixedRpm;
            speedText.Text = cfg.FixedRpm.ToString("N0", CultureInfo.CurrentCulture) + " RPM";
            gearLight.IsChecked = cfg.GearLight; powerOn.IsChecked = cfg.PowerOnStart; sleepOff.IsChecked = cfg.SuspendTurnOff;
            followButton.IsChecked = !cfg.FollowCoolerButton;
            laptopFollow.IsChecked = cfg.LaptopFollow;
            flydigiCompat.IsChecked = cfg.FlydigiCompat;
            laptopFollow.Visibility = info.Laptop?.Supported == true || cfg.LaptopFollow ? Visibility.Visible : Visibility.Collapsed;
            fnq.IsChecked = cfg.FnQEnabled;
            fnq.Visibility = info.FnQSupported || cfg.FnQEnabled ? Visibility.Visible : Visibility.Collapsed;
            fnqRows.Visibility = cfg.FnQEnabled ? Visibility.Visible : Visibility.Collapsed;
            fnq.ToolTip = (info.FnQMode is { } now ? "Power mode now: " + (now == "GodMode" ? "Custom" : now) + ". " : "")
                + "When you change the laptop's power mode with Fn+Q, the cooler turns to the gear chosen for that mode below (automatic control turns off, as when you pick a gear). Pathweft only reads the power mode";
            foreach (var (mode, combo) in fnqChoices)
            {
                var (gear, level) = cfg.FnQTarget(mode);
                combo.SelectedItem = combo.Items.Cast<Choice>().FirstOrDefault(c => c.Id == gear + "/" + level);
            }
            startStopOn.IsChecked = cfg.SmartStartStop is "immediate" or "delayed";
            startStopRow.Visibility = startStopOn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            if (startStopOn.IsChecked == true) startStop.SelectedItem = startStop.Items.Cast<Choice>().FirstOrDefault(c => c.Id == cfg.SmartStartStop);
            // THERM-53: hide controls the BS1 lacks (lights, gear speeds, smart start/stop, gear light, maintenance).
            bool bs1 = info?.IsBs1 == true;
            Visibility bs23Only = bs1 ? Visibility.Collapsed : Visibility.Visible;
            lights.Visibility = brightness.Visibility = brightnessText.Visibility = speedPill.Visibility = lightControls.Visibility = bs23Only;
            editSpeeds.Visibility = gearLight.Visibility = startStopOn.Visibility = bs23Only;
            maintInit.Visibility = maintClearLatch.Visibility = maintFactoryReset.Visibility = bs23Only;
            // A4: hide the BS2/BS3 debug console row for BS1.
            debugHexInput.Visibility = debugSend.Visibility = bs23Only;
            if (bs1) { speedsPanel.Visibility = Visibility.Collapsed; startStopRow.Visibility = Visibility.Collapsed; debugOutput.Visibility = Visibility.Collapsed; }
        }
        finally { filling = false; }
        Buttons();
    }
}
