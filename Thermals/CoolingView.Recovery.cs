using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FileExplorer.Thermals;

// Ported from THRM frontend ConnectionRecoveryPanel.tsx and internal/guiapp/diagnostics_api.go (695dfb5).
internal sealed partial class CoolingView
{
    readonly StackPanel recoveryRow = new(), connectionGuide = new() { Visibility = Visibility.Collapsed };
    readonly TextBlock powerHint = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 5) },
        recoverySteps = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 6) };
    readonly Button reconnect = new() { Content = "Reconnect" }, testTemperature = new() { Content = "Test temperature" },
        exportDiagnostics = new() { Content = "Export diagnostics" };
    Task recoveryAction = Task.CompletedTask, keepSettingsAction = Task.CompletedTask;
    bool recovering;

    void BuildRecovery()
    {
        recoveryRow.Children.Add(result);
        powerHint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetName(powerHint, "Cooler power limit");
        recoveryRow.Children.Add(powerHint);
        connectionGuide.Children.Add(Label("Connection guide"));
        connectionGuide.Children.Add(recoverySteps);
        var actions = new WrapPanel();
        foreach (var b in new[] { reconnect, testTemperature, exportDiagnostics }) { StyleLightAction(b); actions.Children.Add(b); }
        reconnect.Click += (_, _) => recoveryAction = RunRecovery(Reconnect);
        testTemperature.Click += (_, _) => recoveryAction = RunRecovery(TestTemperature);
        exportDiagnostics.Click += (_, _) => recoveryAction = RunRecovery(ExportDiagnostics);
        connectionGuide.Children.Add(actions);
        recoveryRow.Children.Add(connectionGuide);
        SetRow(recoveryRow, 2); Children.Add(recoveryRow);
    }

    void FillRecovery()
    {
        bool connected = info?.Connected == true;
        powerHint.Text = CoolerClient.PowerHint(info?.MaxCode, connected, info?.Model) ?? "";
        powerHint.Visibility = powerHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        bool missing = info is { Connected: true, SampleReady: true } && (info.LightTemp == null || !string.IsNullOrEmpty(info.SensorError));
        connectionGuide.Visibility = !connected || missing ? Visibility.Visible : Visibility.Collapsed;
        bool deliberate = info?.State == "disconnected";
        recoverySteps.Text = connected ? "Temperature monitoring needs attention. Close other fan or sensor tools and test again. Export diagnostics if it still fails."
            : deliberate ? "The cooler was disconnected on purpose. Use Connect on the Cooling tab to connect it again."
            : info == null ? "The hardware service did not answer. Check the service before trying to reconnect."
            : "Power the cooler on and connect it. Close other fan or sensor tools, then reconnect. Export diagnostics if it still fails.";
        reconnect.Visibility = info == null || connected || deliberate ? Visibility.Collapsed : Visibility.Visible;
        reconnect.IsEnabled = testTemperature.IsEnabled = exportDiagnostics.IsEnabled = !recovering;
        connection.IsEnabled = !recovering;
    }

    async Task RunRecovery(Func<Task> action)
    {
        if (recovering) return;
        recovering = true;
        FillRecovery();
        try { await action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException or ArgumentException)
        {
            Show(ex is OperationCanceledException ? "The hardware service did not answer in time" : ex.Message, "TransferWarn");
        }
        finally { recovering = false; FillRecovery(); }
    }

    async Task Reconnect()
    {
        if (info is null or { Connected: true } or { State: "disconnected" }) return;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var answer = await CoolerClient.SetAsync(new { connection = "connect", retry = true }, cancel.Token);
        Show(answer == null ? "The hardware service did not answer" : "Reconnection requested", answer == null ? "TransferWarn" : "Accent");
        await RefreshAsync();
    }

    async Task TestTemperature()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var reading = await CoolerClient.TestTemperatureAsync(cancel.Token);
        if (reading == null) { Show("The hardware service did not answer", "TransferWarn"); return; }
        string source = reading.Source switch { "cpu" => "CPU", "gpu" => "GPU", _ => "Hottest of CPU and GPU" };
        string sensor = string.IsNullOrWhiteSpace(reading.Sensor) ? "" : $" · {reading.Sensor}";
        Show(reading.Temperature is double t ? $"Temperature test: {t:0.#} °C ({source}{sensor})"
            : "No valid temperature reading" + (string.IsNullOrWhiteSpace(reading.Error) ? "" : ": " + reading.Error),
            reading.Temperature.HasValue ? "Accent" : "TransferWarn");
    }

    string ChooseDiagnosticsPath()
    {
#if DEBUG
        if (DiagnosticsPathForVerification != null) return DiagnosticsPathForVerification();
#endif
        var dialog = new SaveFileDialog { Title = "Export cooler diagnostics", Filter = "ZIP archive (*.zip)|*.zip", DefaultExt = ".zip",
            AddExtension = true, FileName = $"Pathweft-cooler-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip" };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }

    async Task ExportDiagnostics()
    {
        string path = ChooseDiagnosticsPath();
        if (string.IsNullOrEmpty(path)) return;
        var status = info;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var diagnostics = await CoolerClient.DiagnosticsAsync(cancel.Token);
        if (diagnostics == null) { Show("The hardware service did not answer; no diagnostics were written", "TransferWarn"); return; }
        int downloadsCount = await DownloadsClient.Shared.GetDiagnosticsCountAsync(cancel.Token);
        var gamePictures = await Task.Run(Games.KeptPictures.OnDisk);
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var stream = zip.CreateEntry("diagnostics.json").Open())
            using (var writer = new Utf8JsonWriter(stream, new() { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteString("app_version", typeof(MainWindow).Assembly.GetName().Version?.ToString());
                writer.WriteString("service_version", diagnostics.ServiceVersion);
                writer.WriteString("windows_version", Environment.OSVersion.VersionString);
                writer.WriteString("cooler_state", status?.State ?? "unavailable");
                writer.WriteString("model", status?.Model);
                writer.WriteNumber("downloads_count", downloadsCount);
                writer.WriteNumber("game_pictures_count", gamePictures.Count);
                writer.WriteNumber("game_pictures_bytes", gamePictures.Bytes);
                writer.WritePropertyName("settings");
                JsonSerializer.Serialize(writer, DiagnosticSettings(status?.Config));
                writer.WriteEndObject();
            }
            using var log = new StreamWriter(zip.CreateEntry("service.log").Open(), new UTF8Encoding(false));
            await log.WriteAsync(diagnostics.LogTail ?? "");
        }
        await File.WriteAllBytesAsync(path, data.ToArray());
        Show("Diagnostics package exported", "Accent");
    }

    static object DiagnosticSettings(CoolerConfigInfo cfg)
    {
        if (cfg == null) return null;
        static string EnumValue(string value, IEnumerable<string> allowed) => allowed.Contains(value) ? value : null;
        var tuning = new Dictionary<string, JsonElement>();
        if (cfg.Raw.TryGetProperty("tuning", out var raw) && raw.ValueKind == JsonValueKind.Object)
            foreach (string key in new[] { "learning", "max_offset", "learn_rate", "learn_window", "learn_delay", "filter_spikes",
                "hysteresis", "target_temp", "min_change", "ramp_up", "ramp_down", "noise_weight" })
                if (raw.TryGetProperty(key, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number)
                    tuning[key] = value;
        var schedule = cfg.Schedule;
        return new
        {
            enabled = cfg.Enabled, mode = EnumValue(cfg.Mode, CoolerClient.Modes), gear = EnumValue(cfg.Gear, CoolerClient.Gears),
            gear_levels = CoolerClient.Gears.Where(cfg.GearLevels.ContainsKey).ToDictionary(key => key, key => EnumValue(cfg.GearLevels[key], CoolerClient.Levels)),
            gear_rpm = cfg.GearRpm, fixed_rpm = cfg.FixedRpm, temp_source = EnumValue(cfg.TempSource, ["max", "cpu", "gpu"]),
            lights = EnumValue(cfg.Lights, CoolerClient.Lights.Select(x => x.Id)), light_speed = EnumValue(cfg.LightSpeed, LightSpeeds), brightness = cfg.Brightness,
            colours = cfg.Colours.Where(x => x == "accent" || x is { Length: 6 } && x.All(Uri.IsHexDigit)).ToArray(),
            bands = cfg.Bands.Select(x => new { min_temp = x.MinTemp, preset = x.Preset }).ToArray(), band_hysteresis = cfg.BandHysteresis,
            gear_light = cfg.GearLight, power_on_start = cfg.PowerOnStart, smart_start_stop = EnumValue(cfg.SmartStartStop, CoolerClient.StartStop),
            suspend_turn_off = cfg.SuspendTurnOff, follow_cooler_button = cfg.FollowCoolerButton, laptop_follow = cfg.LaptopFollow,
            read_gpu = cfg.ReadGpu, update_seconds = cfg.UpdateSeconds, samples = cfg.Samples, tuning,
            schedule = new { enabled = schedule.Enabled, rule_count = schedule.Rules.Length },
            profiles = new { count = cfg.Profiles.Length, active_index = Array.FindIndex(cfg.Profiles, p => p.Id == cfg.ActiveProfile) }
        };
    }

    Task SendKeepSettings() => Send(new { follow_cooler_button = followButton.IsChecked != true });

#if DEBUG
    internal static object DiagnosticSettingsForVerification(CoolerConfigInfo config) => DiagnosticSettings(config);
    internal Func<string> DiagnosticsPathForVerification;
    // THERM-47: the Smart start/stop switch and its timing row.
    internal bool StartStopRowShownForVerification => startStopRow.Visibility == Visibility.Visible;
    internal Task StartStopForVerification(bool? on, string timing)
    {
        if (timing != null) startStop.SelectedItem = startStop.Items.Cast<Choice>().First(c => c.Id == timing);
        if (on is bool value) { startStopOn.IsChecked = value; startStopOn.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent)); }
        return startStopAction;
    }
    internal bool ConnectionGuideForVerification => connectionGuide.Visibility == Visibility.Visible;
    internal string KeepSettingsLabelForVerification => (string)followButton.Content;
    internal Task KeepSettingsForVerification(bool value)
    {
        followButton.IsChecked = value;
        followButton.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        return keepSettingsAction;
    }
    internal Task ReconnectForVerification() => ClickRecoveryForVerification(reconnect);
    internal Task TestTemperatureForVerification() => ClickRecoveryForVerification(testTemperature);
    internal Task ExportDiagnosticsForVerification() => ClickRecoveryForVerification(exportDiagnostics);
    Task ClickRecoveryForVerification(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return recoveryAction;
    }
#endif
}
