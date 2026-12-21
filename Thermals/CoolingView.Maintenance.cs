// THERM-50 (docs/THERMALS-COOLER.md): controller maintenance UI in Device information, adapted from THRM
// (github.com/TIANLI0/THRM, commit 695dfb5, internal/coreapp/system_device.go and ipc_handlers_device.go; MIT).
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer.Thermals;

internal sealed partial class CoolingView
{
    readonly Button maintInit = new() { Content = "Initialize", Margin = new(0, 4, 8, 4) };
    readonly Button maintClearLatch = new() { Content = "Clear initialization latch", Margin = new(0, 4, 8, 4) };
    readonly Button maintFactoryReset = new() { Content = "Factory re-initialize", Margin = new(0, 4, 8, 4) };
    readonly TextBlock maintStatus = new() { Margin = new(0, 2, 0, 6), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    bool maintBusy;

    void BuildMaintenance()
    {
        devicePanel.Children.Add(Label("Maintenance"));
        var row = new WrapPanel();
        foreach (var b in new[] { maintInit, maintClearLatch, maintFactoryReset })
        {
            b.SetResourceReference(StyleProperty, "AuxiliaryAction");
            AutomationProperties.SetName(b, (string)b.Content);
            row.Children.Add(b);
        }
        maintInit.ToolTip = "Sends Initialize (0x03) to the controller, then replays Pathweft's settings and refreshes Device information";
        maintClearLatch.ToolTip = "Clears the controller's initialization latch (0x05) and refreshes Device information without replaying settings";
        maintFactoryReset.ToolTip = "Resets the four gear speeds to 1,700, 2,400, 3,000 and 4,000 RPM and rebuilds startup and light state (0x06), then replays Pathweft's settings";

        maintInit.Click += (_, _) => _ = RunMaintenanceAsync("initialize",
            "Initialize controller",
            "Send Initialize (0x03) to the cooler? Pathweft will replay its settings and refresh Device information afterwards.");
        maintClearLatch.Click += (_, _) => _ = RunMaintenanceAsync("clear_latch",
            "Clear initialization latch",
            "Send Clear initialization latch (0x05) to the cooler? Pathweft will refresh Device information without replaying settings.");
        maintFactoryReset.Click += (_, _) => _ = RunMaintenanceAsync("factory_reset",
            "Factory re-initialize",
            "Send Factory re-initialize (0x06) to the cooler? The four gear speeds go back to 1,700, 2,400, 3,000 and 4,000 RPM and startup and light state are rebuilt on the cooler. Pathweft will replay its own settings afterwards.");

        devicePanel.Children.Add(row);
        maintStatus.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        AutomationProperties.SetName(maintStatus, "Maintenance result");
        devicePanel.Children.Add(maintStatus);
    }

    async Task RunMaintenanceAsync(string action, string title, string prompt)
    {
        if (maintBusy) return;
        bool confirmed = AskForVerification != null
            ? AskForVerification(title, prompt) != null
            : PromptDialog.Choose(Window.GetWindow(this), title, prompt, "Continue", "Cancel") == 0;
        if (!confirmed) return;

        maintBusy = true;
        maintInit.IsEnabled = maintClearLatch.IsEnabled = maintFactoryReset.IsEnabled = false;
        maintStatus.Visibility = Visibility.Collapsed;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var res = await CoolerClient.MaintenanceAsync(action, cancel.Token);
            if (res == null)
            {
                Show(HardwareClient.Shared.LastError ?? "The hardware service did not answer", "RiskHigh");
                return;
            }
            var failed = res.Steps.Where(s => !s.Ok).Select(s => $"{s.Step}: {s.Error}").ToArray();
            string summary = res.Outcome == "partial"
                ? $"Completed with errors ({string.Join("; ", failed)})"
                : res.AlreadyInitialized ? "Already initialized; settings replayed"
                : action == "clear_latch" ? "Initialization latch cleared"
                : "Maintenance complete";
            maintStatus.Text = summary;
            maintStatus.Visibility = Visibility.Visible;
            Show(summary, res.Outcome == "partial" ? "TransferWarn" : "NetworkAllowed");
            if (res.Device != null) ApplyDeviceDetails(res.Device);
            await RefreshAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.IO.IOException)
        {
            maintStatus.Text = ex.Message;
            maintStatus.Visibility = Visibility.Visible;
            Show(ex.Message, "RiskHigh");
        }
        finally
        {
            maintBusy = false;
            maintInit.IsEnabled = maintClearLatch.IsEnabled = maintFactoryReset.IsEnabled = true;
        }
    }
}
