using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer.Thermals;

// Sensor recovery UI adapted from THRM DeviceStatus.tsx (https://github.com/TIANLI0/THRM, 695dfb5).
internal sealed partial class CoolingView
{
    const string ReinitializeSensors = "Reinitialize temperature monitoring";
    Button temperatureTest, temperatureReset, pawnIoReinstall, warningReset;
    StackPanel temperatureWarning;
    TextBlock sensorMaintenanceResult, temperatureWarningText;
    bool sensorActionRunning;

    void BuildSensorMaintenance()
    {
        devicePanel.Children.Add(Label("Sensors"));
        var actions = new WrapPanel();
        temperatureTest = SensorButton("Test sensors", () => RunSensorAction(TestSelectedSensors));
        temperatureReset = SensorButton(ReinitializeSensors, () => RunSensorAction(RecoverSelectedSensors));
        pawnIoReinstall = SensorButton("Reinstall PawnIO", () => RunSensorAction(ReinstallPawnIo));
        pawnIoReinstall.Visibility = PawnIoMaintenance.FindInstaller() != null ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in new[] { temperatureTest, temperatureReset, pawnIoReinstall }) actions.Children.Add(button);
        devicePanel.Children.Add(actions);
        sensorMaintenanceResult = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        devicePanel.Children.Add(sensorMaintenanceResult);
    }

    void FillSensorWarning(bool warning, string detail)
    {
        if (temperatureWarning == null)
        {
            if (!warning) return;
            temperatureWarning = new();
            temperatureWarningText = new TextBlock { TextWrapping = TextWrapping.Wrap };
            temperatureWarningText.SetResourceReference(TextBlock.ForegroundProperty, "RiskHigh");
            warningReset = SensorButton(ReinitializeSensors, () => RunSensorAction(RecoverSelectedSensors));
            warningReset.HorizontalAlignment = HorizontalAlignment.Left;
            temperatureWarning.Children.Add(temperatureWarningText);
            temperatureWarning.Children.Add(warningReset);
            recoveryRow.Children.Insert(1, temperatureWarning);
        }
        temperatureWarningText.Text = detail ?? "Pathweft could not read temperature data. Try reinitializing temperature monitoring and try again.";
        warningReset.IsEnabled = !sensorActionRunning;
        temperatureWarning.Visibility = warning ? Visibility.Visible : Visibility.Collapsed;
    }

    Button SensorButton(string label, Func<Task> click)
    {
        var button = new Button { Content = label };
        StyleLightAction(button);
        button.Click += async (_, _) => await click();
        return button;
    }

    async Task RunSensorAction(Func<Task> action)
    {
        if (sensorActionRunning) return;
        sensorActionRunning = true;
        Enable(false);
        try { await action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException
            or System.ComponentModel.Win32Exception or JsonException or System.Security.SecurityException)
        {
            ShowSensorResult(ex is OperationCanceledException ? "Temperature operation ended without a reply; its result is unknown." : ex.Message, false);
        }
        finally { sensorActionRunning = false; Enable(true); }
        await RefreshAsync();

        void Enable(bool value)
        {
            foreach (var button in new[] { temperatureTest, temperatureReset, pawnIoReinstall, warningReset })
                if (button != null) button.IsEnabled = value;
        }
    }

    async Task TestSelectedSensors()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var answer = await HardwareClient.TestSensorsAsync(cancel.Token);
        if (answer is { } root && root.TryGetProperty("reading", out var reading)) ShowSensorResult(DescribeSensors(reading), true);
        else ShowSensorResult(HardwareClient.Shared.LastError ?? "The hardware service did not answer.", false);
    }

    async Task RecoverSelectedSensors()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var answer = await HardwareClient.RecoverSensorsAsync(cancel.Token);
        if (answer is not { } root || !root.TryGetProperty("after", out var after))
        {
            ShowSensorResult(HardwareClient.Shared.LastError ?? "No recovery result was returned.", false);
            return;
        }
        var error = HardwareClient.Text(root, "recovery_error");
        bool fresh = new[] { "cpu", "gpu" }.Any(name => after.TryGetProperty(name, out var item)
            && HardwareClient.Number(item, "value") != null && !(HardwareClient.Text(item, "source")?.StartsWith("Fallback (last valid", StringComparison.Ordinal) ?? true));
        ShowSensorResult((error == null ? "" : error + "\n") + "Before: " + DescribeSensors(root.GetProperty("before"))
            + "\nAfter: " + DescribeSensors(after), error == null && fresh);
    }

    async Task ReinstallPawnIo()
    {
        if (PawnIoMaintenance.FindInstaller() == null)
        {
            pawnIoReinstall.Visibility = Visibility.Collapsed;
            ShowSensorResult("No local PawnIO installer was found.", false);
            return;
        }
        if (PromptDialog.Choose(Window.GetWindow(this), "Reinstall PawnIO?", PawnIoMaintenance.Confirmation, "Reinstall", "Cancel") != 0) return;
        await using var worker = new MaintenanceClient();
        var reply = await worker.Start(new("reinstall-pawnio", null, null, null), true);
        if (!reply.Ok) { ShowSensorResult(reply.Message, false); return; }
        var result = JsonSerializer.Deserialize<PawnIoMaintenance.Result>(reply.Message);
        if (result == null) { ShowSensorResult("No installer result was returned.", false); return; }
        ShowSensorResult(result.Describe(), result.Success && result.Warning == null);
    }

    static string DescribeSensors(JsonElement reading)
    {
        string Describe(string name, string label) => reading.TryGetProperty(name, out var value) && HardwareClient.Number(value, "value") is double temp
            ? $"{label}: {temp:0.#} °C ({HardwareClient.Text(value, "source")}, {HardwareClient.Number(value, "age_ms") / 1000:0.0} s old)"
            : label + ": no reading";
        string failure = HardwareClient.Text(reading, "last_failure");
        return Describe("cpu", "CPU") + " · " + Describe("gpu", "GPU") + (failure == null ? "" : " · Last failure: " + failure);
    }

    void ShowSensorResult(string text, bool ok)
    {
        if (sensorMaintenanceResult != null)
        {
            sensorMaintenanceResult.Text = text;
            sensorMaintenanceResult.Visibility = Visibility.Visible;
            sensorMaintenanceResult.SetResourceReference(TextBlock.ForegroundProperty, ok ? "Muted" : "RiskHigh");
        }
        Show(text, ok ? "Accent" : "RiskHigh");
    }
}
