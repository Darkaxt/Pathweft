// THERM-54 (docs/THERMALS-COOLER.md): Firmware update group under Device information, shown only while Debug mode is on.
// Ported from THRM (https://github.com/TIANLI0/THRM, commit 695dfb5, frontend FirmwareUpdatePanel.tsx; MIT).
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FileExplorer.Thermals;

internal sealed partial class CoolingView
{
    readonly StackPanel firmwarePanel = new() { Margin = new(0, 8, 0, 6), Visibility = Visibility.Collapsed };
    readonly TextBlock fwDeviceSummary = new() { Margin = new(0, 2, 0, 4), TextWrapping = TextWrapping.Wrap };
    readonly TextBlock fwIspHint = new() { Margin = new(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    readonly Button fwCheckBtn = new() { Content = "Check firmware", Margin = new(0, 2, 8, 4) };
    readonly Button fwPickLocalBtn = new() { Content = "Choose file", Margin = new(0, 2, 8, 4) };
    readonly Button fwInstallDriverBtn = new() { Content = "Install driver", Margin = new(0, 2, 8, 4), Visibility = Visibility.Collapsed };
    readonly Button fwRemoveDriverBtn = new() { Content = "Remove driver", Margin = new(0, 2, 8, 4), Visibility = Visibility.Collapsed };
    readonly ListView fwList = new() { MaxHeight = 160, Margin = new(0, 4, 0, 4) };
    readonly TextBlock fwLocalLabel = new() { Margin = new(0, 2, 0, 4), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    readonly Button fwFlashBtn = new() { Content = "Flash", Margin = new(0, 4, 8, 4), HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = false };
    readonly TextBlock fwProgressText = new() { Margin = new(0, 2, 0, 2), Visibility = Visibility.Collapsed };
    readonly ProgressBar fwProgressBar = new() { Height = 6, Minimum = 0, Maximum = 100, Margin = new(0, 0, 0, 4), Visibility = Visibility.Collapsed };
    readonly TextBox fwLogBox = new()
    {
        IsReadOnly = true,
        TextWrapping = TextWrapping.Wrap,
        MaxHeight = 140,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Margin = new(0, 2, 0, 4),
        Visibility = Visibility.Collapsed,
    };

    readonly DispatcherTimer fwTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    CoolerFirmwareStatus fwStatus;
    CoolerFirmwareItem[] fwItems = [];
    string fwLocalPath;
    string fwLastConnectedModel;
    string fwJobId;
    bool fwChecking, fwDriverBusy, fwFlashing, fwCloseHooked;

    internal bool IsFirmwareFlashing => fwFlashing;

    void BuildFirmware()
    {
        firmwarePanel.Children.Add(Label("Firmware update"));

        fwDeviceSummary.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        AutomationProperties.SetName(fwDeviceSummary, "Firmware update device status");
        firmwarePanel.Children.Add(fwDeviceSummary);

        fwIspHint.SetResourceReference(TextBlock.ForegroundProperty, "TransferWarn");
        fwIspHint.Text = "Put the cooler into download mode: hold the button on the cooler, then plug in USB.";
        firmwarePanel.Children.Add(fwIspHint);

        var actions = new WrapPanel();
        foreach (var b in new[] { fwCheckBtn, fwPickLocalBtn, fwInstallDriverBtn, fwRemoveDriverBtn })
        {
            b.SetResourceReference(StyleProperty, b == fwRemoveDriverBtn && !settingsPage ? "Ghost" : "AuxiliaryAction");
            AutomationProperties.SetName(b, (string)b.Content);
            actions.Children.Add(b);
        }
        fwCheckBtn.Click += (_, _) => _ = CheckFirmwareCatalogueAsync();
        fwPickLocalBtn.Click += (_, _) => PickLocalFirmwareFile();
        fwInstallDriverBtn.Click += (_, _) => _ = RunFirmwareDriverActionAsync(install: true);
        fwRemoveDriverBtn.Click += (_, _) => _ = RunFirmwareDriverActionAsync(install: false);
        firmwarePanel.Children.Add(actions);

        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "Firmware", Width = 170, DisplayMemberBinding = new Binding("Name") });
        grid.Columns.Add(new GridViewColumn { Header = "Source", Width = 150, DisplayMemberBinding = new Binding("SourceLabel") });
        grid.Columns.Add(new GridViewColumn { Header = "Version", Width = 90, DisplayMemberBinding = new Binding("Version") });
        grid.Columns.Add(new GridViewColumn { Header = "Notes", Width = 220, DisplayMemberBinding = new Binding("Info") });
        fwList.View = grid;
        AutomationProperties.SetName(fwList, "Available firmware");
        fwList.SelectionChanged += (_, _) =>
        {
            if (fwList.SelectedItem is CoolerFirmwareItem)
            {
                fwLocalPath = null;
                fwLocalLabel.Visibility = Visibility.Collapsed;
            }
            UpdateFirmwareButtons();
        };
        firmwarePanel.Children.Add(fwList);

        fwLocalLabel.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        firmwarePanel.Children.Add(fwLocalLabel);

        fwFlashBtn.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(fwFlashBtn, "Flash firmware");
        fwFlashBtn.Click += (_, _) => _ = StartFirmwareFlashAsync();
        firmwarePanel.Children.Add(fwFlashBtn);

        fwProgressText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        firmwarePanel.Children.Add(fwProgressText);
        firmwarePanel.Children.Add(fwProgressBar);

        fwLogBox.SetResourceReference(TextBox.ForegroundProperty, "Palette.E8EEF6");
        AutomationProperties.SetName(fwLogBox, "Firmware flash log");
        firmwarePanel.Children.Add(fwLogBox);

        fwTimer.Tick += (_, _) => _ = RefreshFirmwareAsync();
        firmwarePanel.IsVisibleChanged += (_, _) =>
        {
            if (firmwarePanel.IsVisible)
            {
                HookFirmwareCloseGuard();
                fwTimer.Start();
                _ = RefreshFirmwareAsync();
            }
            else if (!fwFlashing)
            {
                fwTimer.Stop();
            }
        };

        devicePanel.Children.Add(firmwarePanel);
    }

    void FillFirmwareVisibility()
    {
        if (info?.Connected == true && !string.IsNullOrWhiteSpace(info.Model))
            fwLastConnectedModel = info.Model;
        bool show = info?.Config?.DebugMode == true;
        firmwarePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show && !fwFlashing) fwTimer.Stop();
    }

    void HookFirmwareCloseGuard()
    {
        if (fwCloseHooked) return;
        if (Window.GetWindow(this) is Window win)
        {
            win.Closing += OnFirmwareWindowClosing;
            fwCloseHooked = true;
        }
    }

    void OnFirmwareWindowClosing(object sender, CancelEventArgs e)
    {
        if (!fwFlashing) return;
        e.Cancel = true;
        Show("Cannot close while flashing cooler firmware.", "TransferWarn");
    }

    async Task RefreshFirmwareAsync()
    {
        if (info?.Config?.DebugMode != true) return;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var st = await CoolerClient.FirmwareStatusAsync(cancel.Token);
            if (st == null || !st.DebugMode) return;
            fwStatus = st;
            if (st.NormalConnected && !string.IsNullOrWhiteSpace(st.ModelName))
                fwLastConnectedModel = st.ModelName;

            string model = string.IsNullOrWhiteSpace(st.ModelName) ? "Unknown device" : st.ModelName;
            string code = string.IsNullOrWhiteSpace(st.DeviceCode) ? "" : $" ({st.DeviceCode})";
            string ver = string.IsNullOrWhiteSpace(st.CurrentVersion) ? "" : $"  ·  Version: {st.CurrentVersion}";
            string ispText = st.DevicePresentIsp
                ? (st.IspCount > 1 ? $"Multiple download-mode devices ({st.IspCount})" : "In download mode")
                : "Waiting for download mode";
            string drvText = st.DevicePresentIsp ? (st.DriverInstalled ? "  ·  Driver ready" : "  ·  Driver needed") : "";
            fwDeviceSummary.Text = $"{model}{code}{ver}  ·  {ispText}{drvText}";
            fwIspHint.Visibility = st.DevicePresentIsp ? Visibility.Collapsed : Visibility.Visible;
            fwInstallDriverBtn.Visibility = st.DevicePresentIsp && !st.DriverInstalled ? Visibility.Visible : Visibility.Collapsed;
            fwRemoveDriverBtn.Visibility = st.DriverInstalled ? Visibility.Visible : Visibility.Collapsed;

            if (!string.IsNullOrEmpty(st.ActiveJobId))
            {
                fwJobId = st.ActiveJobId;
                var job = await CoolerClient.FirmwareJobAsync(fwJobId, cancel.Token);
                if (job != null) ApplyFirmwareJob(job);
            }
            UpdateFirmwareButtons();
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or IOException) { }
    }

    async Task CheckFirmwareCatalogueAsync()
    {
        if (fwChecking || fwFlashing) return;
        fwChecking = true;
        UpdateFirmwareButtons();
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var items = await CoolerClient.FirmwareCatalogueAsync(cancel.Token);
            if (items == null)
            {
                Show(HardwareClient.Shared.LastError ?? "The hardware service did not answer.", "TransferWarn");
                return;
            }
            fwItems = items;
            fwList.ItemsSource = fwItems;
            if (fwItems.Length > 0) fwList.SelectedIndex = 0;
            else Show("No firmware available.", "TransferWarn");
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or IOException)
        {
            Show(ex.Message, "TransferWarn");
        }
        finally
        {
            fwChecking = false;
            UpdateFirmwareButtons();
        }
    }

    void PickLocalFirmwareFile()
    {
        if (fwFlashing) return;
        var dlg = new OpenFileDialog
        {
            Title = "Choose cooler firmware file",
            Filter = "Firmware files (*.hex;*.bin)|*.hex;*.bin|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true || string.IsNullOrWhiteSpace(dlg.FileName)) return;
        fwList.SelectedItem = null;
        fwLocalPath = dlg.FileName;
        fwLocalLabel.Text = "Local file: " + Path.GetFileName(fwLocalPath);
        fwLocalLabel.Visibility = Visibility.Visible;
        UpdateFirmwareButtons();
    }

    async Task RunFirmwareDriverActionAsync(bool install)
    {
        if (fwDriverBusy || fwFlashing) return;
        string title = install ? "Install WinUSB driver?" : "Remove download-mode device node?";
        string detail = install
            ? "Install the Windows inbox WinUSB driver (winusb.inf) for the cooler's download-mode USB device through Pathweft's elevated session?"
            : "Remove the cooler's download-mode USB device node using pnputil through Pathweft's elevated session?";
        string okLabel = install ? "Install driver" : "Remove driver";
        if (PromptDialog.Choose(Window.GetWindow(this), title, detail, okLabel, "Cancel") != 0) return;

        fwDriverBusy = true;
        UpdateFirmwareButtons();
        try
        {
            await using var worker = new MaintenanceClient();
            var reply = await worker.Start(new(install ? "install-cooler-winusb" : "remove-cooler-winusb", null, null, null), true);
            if (!reply.Ok) { Show(reply.Message, "RiskHigh"); return; }
            var res = JsonSerializer.Deserialize<CoolerFirmwareDriverMaintenance.Result>(reply.Message);
            if (res == null) { Show("No driver maintenance result was returned.", "RiskHigh"); return; }
            Show(res.Message, res.Success ? "Accent" : "RiskHigh");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException or JsonException)
        {
            Show(ex.Message, "RiskHigh");
        }
        finally
        {
            fwDriverBusy = false;
            await RefreshFirmwareAsync();
        }
    }

    async Task StartFirmwareFlashAsync()
    {
        if (fwFlashing || fwStatus is not { DevicePresentIsp: true }) return;
        var selectedItem = fwList.SelectedItem as CoolerFirmwareItem;
        if (selectedItem == null && string.IsNullOrWhiteSpace(fwLocalPath)) return;

        string model = !string.IsNullOrWhiteSpace(fwStatus.ModelName) ? fwStatus.ModelName
            : !string.IsNullOrWhiteSpace(selectedItem?.DeviceCode) ? selectedItem.DeviceCode
            : !string.IsNullOrWhiteSpace(fwLastConnectedModel) ? fwLastConnectedModel
            : !string.IsNullOrWhiteSpace(fwStatus.DeviceCode) ? fwStatus.DeviceCode
            : "Unknown cooler";
        string imageDesc = selectedItem != null ? $"{selectedItem.Name} ({selectedItem.Version})" : Path.GetFileName(fwLocalPath);
        string sourceDesc = selectedItem != null ? selectedItem.SourceLabel : "Local file";
        string detail = $"Model: {model}\nImage: {imageDesc}\nSource: {sourceDesc}\n\n"
            + "A failed flash can leave the cooler unusable until reflashed. Do not disconnect the cooler while flashing.";

        if (PromptDialog.Choose(Window.GetWindow(this), "Flash cooler firmware?", detail, "Flash", "Cancel") != 0) return;

        byte[] localBytes = null;
        string localName = null;
        if (selectedItem == null)
        {
            const int maxLocalBytes = 2 * 1024 * 1024;
            try
            {
                var fi = new FileInfo(fwLocalPath);
                if (!fi.Exists) { Show("The selected firmware file no longer exists.", "RiskHigh"); return; }
                if (fi.Length == 0) { Show("The selected firmware file is empty.", "RiskHigh"); return; }
                if (fi.Length > maxLocalBytes) { Show($"The selected firmware file exceeds the {maxLocalBytes} byte limit.", "RiskHigh"); return; }
                localBytes = await File.ReadAllBytesAsync(fwLocalPath);
                localName = fi.Name;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Show("Could not read the selected firmware file: " + ex.Message, "RiskHigh");
                return;
            }
        }

        fwFlashing = true;
        fwProgressBar.Value = 0;
        fwProgressText.Text = "Starting...";
        fwProgressText.Visibility = Visibility.Visible;
        fwProgressBar.Visibility = Visibility.Visible;
        fwLogBox.Text = "";
        fwLogBox.Visibility = Visibility.Visible;
        UpdateFirmwareButtons();

        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var job = await CoolerClient.FirmwareFlashAsync(selectedItem?.Id, localBytes, localName, confirmed: true, cancel.Token);
            if (job == null)
            {
                fwFlashing = false;
                Show(HardwareClient.Shared.LastError ?? "The hardware service did not start the flash.", "RiskHigh");
                UpdateFirmwareButtons();
                return;
            }
            fwJobId = job.Id;
            ApplyFirmwareJob(job);
            fwTimer.Start();
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or IOException)
        {
            fwFlashing = false;
            Show(ex.Message, "RiskHigh");
            UpdateFirmwareButtons();
        }
    }

    void ApplyFirmwareJob(CoolerFirmwareJobState job)
    {
        bool running = job.State == "running";
        bool wasFlashing = fwFlashing;
        fwFlashing = running;

        if (job.Logs.Length > 0)
        {
            fwLogBox.Text = string.Join(Environment.NewLine, job.Logs);
            fwLogBox.ScrollToEnd();
            fwLogBox.Visibility = Visibility.Visible;
        }

        if (running)
        {
            int pct = job.BytesTotal > 0 ? (int)Math.Round(job.BytesDone * 100.0 / job.BytesTotal) : 0;
            string phase = job.Phase switch { "verify" => "Verifying", "write" => "Writing", _ => "Preparing" };
            fwProgressText.Text = job.BytesTotal > 0 ? $"{phase} {pct}%" : phase;
            fwProgressBar.Value = Math.Clamp(pct, 0, 100);
            fwProgressText.Visibility = Visibility.Visible;
            fwProgressBar.Visibility = Visibility.Visible;
        }
        else
        {
            fwProgressText.Visibility = Visibility.Collapsed;
            fwProgressBar.Visibility = Visibility.Collapsed;
            if (wasFlashing)
                Show(string.IsNullOrWhiteSpace(job.Message) ? (job.Success == true ? "Flashing done, device reset." : "Flashing failed.") : job.Message,
                    job.Success == true ? "Accent" : "RiskHigh");
        }
        UpdateFirmwareButtons();
    }

    void UpdateFirmwareButtons()
    {
        bool hasSelection = fwList.SelectedItem is CoolerFirmwareItem || !string.IsNullOrWhiteSpace(fwLocalPath);
        bool ispReady = fwStatus is { DevicePresentIsp: true, IspCount: 1 };
        fwCheckBtn.IsEnabled = !fwChecking && !fwFlashing;
        fwPickLocalBtn.IsEnabled = !fwFlashing;
        fwInstallDriverBtn.IsEnabled = !fwDriverBusy && !fwFlashing;
        fwRemoveDriverBtn.IsEnabled = !fwDriverBusy && !fwFlashing;
        fwFlashBtn.IsEnabled = hasSelection && ispReady && !fwFlashing && !fwDriverBusy;
        fwFlashBtn.Content = fwFlashing ? "Flashing..." : "Flash";
    }
}
