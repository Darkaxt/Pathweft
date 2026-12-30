// THERM-52 (docs/THERMALS-COOLER.md): Debug panel under Device information (frame history, debug details and raw
// console), adapted from THRM (github.com/TIANLI0/THRM, commit 695dfb5, frontend ControlPanel.tsx; MIT).
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace FileExplorer.Thermals;

internal sealed partial class CoolingView
{
    readonly StackPanel debugPanel = new() { Margin = new(0, 8, 0, 6) };
    readonly Button debugRefresh = new() { Content = "Refresh debug", Margin = new(0, 4, 8, 6), HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock debugDetails = new() { Margin = new(0, 2, 0, 6), TextWrapping = TextWrapping.Wrap };
    readonly ListView debugFrameList = new() { MaxHeight = 220, Margin = new(0, 2, 0, 6) };
    readonly TextBox debugHexInput = new() { MinWidth = 220, Margin = new(0, 4, 8, 6), VerticalContentAlignment = VerticalAlignment.Center };
    readonly Button debugSend = new() { Content = "Send", Margin = new(0, 4, 8, 6) };
    readonly TextBlock debugOutput = new() { Margin = new(0, 2, 0, 6), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    bool debugBusy;

    void BuildDebug()
    {
        debugPanel.Children.Add(Label("Debug"));
        debugRefresh.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(debugRefresh, "Refresh debug");
        debugRefresh.Click += (_, _) => _ = LoadDebugAsync();
        debugPanel.Children.Add(debugRefresh);

        debugDetails.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        AutomationProperties.SetName(debugDetails, "Debug details");
        debugPanel.Children.Add(debugDetails);

        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "#", Width = 44, DisplayMemberBinding = new Binding("Id") });
        grid.Columns.Add(new GridViewColumn { Header = "Dir", Width = 38, DisplayMemberBinding = new Binding("Direction") });
        grid.Columns.Add(new GridViewColumn { Header = "Cmd", Width = 54, DisplayMemberBinding = new Binding("Command") });
        grid.Columns.Add(new GridViewColumn { Header = "Sum", Width = 46, DisplayMemberBinding = new Binding("Checksum") });
        grid.Columns.Add(new GridViewColumn { Header = "Decoded", Width = 220, DisplayMemberBinding = new Binding("Decoded") });
        grid.Columns.Add(new GridViewColumn { Header = "Frame hex", Width = 220, DisplayMemberBinding = new Binding("FrameHex") });
        debugFrameList.View = grid;
        AutomationProperties.SetName(debugFrameList, "HID frame history");
        debugPanel.Children.Add(debugFrameList);

        var presets = new WrapPanel { Margin = new(0, 2, 0, 4) };
        foreach (var (hex, label) in CoolerClient.DebugReadPresets)
        {
            var btn = new Button { Content = label, Margin = new(0, 2, 6, 2) };
            btn.SetResourceReference(StyleProperty, settingsPage ? "Tab" : "Ghost");
            AutomationProperties.SetName(btn, "Debug preset " + label);
            string h = hex;
            btn.Click += (_, _) => _ = SendDebugCommandAsync(h, confirmed: false);
            presets.Children.Add(btn);
        }
        debugPanel.Children.Add(presets);

        var consoleRow = new WrapPanel();
        AutomationProperties.SetName(debugHexInput, "Debug hex command");
        debugHexInput.ToolTip = "Command with payload (e.g. 01), bare frame (5A A5 ...), or report-prefixed frame (02 5A A5 ...)";
        debugHexInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = SendDebugCommandAsync(debugHexInput.Text, confirmed: false); } };
        debugSend.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(debugSend, "Send debug command");
        debugSend.Click += (_, _) => _ = SendDebugCommandAsync(debugHexInput.Text, confirmed: false);
        consoleRow.Children.Add(debugHexInput);
        consoleRow.Children.Add(debugSend);
        debugPanel.Children.Add(consoleRow);

        debugOutput.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        AutomationProperties.SetName(debugOutput, "Debug command output");
        debugPanel.Children.Add(debugOutput);

        devicePanel.Children.Add(debugPanel);
    }

    async Task LoadDebugAsync()
    {
        if (debugBusy) return;
        debugBusy = true;
        debugRefresh.IsEnabled = false;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var dbg = await CoolerClient.DebugAsync(cancel.Token);
            if (dbg == null)
            {
                debugDetails.Text = HardwareClient.Shared.LastError ?? "The hardware service did not answer.";
                debugFrameList.ItemsSource = null;
                return;
            }
            debugDetails.Text = $"Debug mode: {(dbg.DebugMode ? "on" : "off")}  ·  State: {dbg.State}  ·  Transport: {dbg.Transport}  ·  Link alive: {dbg.LinkAlive}  ·  Sample ready: {dbg.SampleReady}";
            debugFrameList.ItemsSource = dbg.Frames;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.IO.IOException)
        {
            debugDetails.Text = ex.Message;
        }
        finally
        {
            debugBusy = false;
            debugRefresh.IsEnabled = true;
        }
    }

    async Task SendDebugCommandAsync(string input, bool confirmed)
    {
        if (debugBusy || string.IsNullOrWhiteSpace(input)) return;
        debugBusy = true;
        debugSend.IsEnabled = false;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var res = await CoolerClient.DebugSendAsync(input.Trim(), 900, confirmed, cancel.Token);
            if (res == null)
            {
                debugOutput.Text = HardwareClient.Shared.LastError ?? "The hardware service did not answer.";
                debugOutput.Visibility = Visibility.Visible;
                return;
            }
            debugOutput.Text = $"TX {res.FrameHex} ({res.Frames.Length} frames seen in {res.WaitMs} ms)" +
                (res.Frames.Length > 0 ? "\n" + string.Join("\n", res.Frames.Select(f => $"#{f.Id} {f.Direction.ToUpperInvariant()} {f.Command} [{f.Checksum}] {f.Decoded}")) : "");
            debugOutput.Visibility = Visibility.Visible;
            debugBusy = false;
            debugSend.IsEnabled = true;
            await LoadDebugAsync();
        }
        catch (InvalidOperationException ex) when (!confirmed && ex.Message.Contains("requires confirmation", StringComparison.OrdinalIgnoreCase))
        {
            debugBusy = false;
            debugSend.IsEnabled = true;
            bool ok = AskForVerification != null
                ? AskForVerification("Send raw command", ex.Message) != null
                : PromptDialog.Choose(Window.GetWindow(this),
                    "Send raw command",
                    ex.Message + " It writes to the cooler's firmware state and Pathweft does not restore its settings afterwards.",
                    "Send", "Cancel") == 0;
            if (ok) await SendDebugCommandAsync(input, confirmed: true);
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.IO.IOException)
        {
            debugOutput.Text = ex.Message;
            debugOutput.Visibility = Visibility.Visible;
            Show(ex.Message, "RiskHigh");
        }
        finally
        {
            debugBusy = false;
            debugSend.IsEnabled = true;
        }
    }
}
