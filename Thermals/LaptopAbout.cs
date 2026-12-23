// LN-24 (docs/LENOVO.md): "About this laptop" section in Settings, Laptop. Maker, model, machine type, serial number
// (hidden until Show is pressed; read from Win32_BIOS on demand and never written to logs, settings, exceptions or MCP),
// BIOS version and date, firmware capabilities, and warranty lookup with user confirmation.
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer.Thermals;

internal sealed class LaptopAbout : StackPanel
{
    readonly TextBlock makerText = Value(), modelText = Value(), typeText = Value(), serialText = Value(), biosText = Value(), supportText = Value(), warrantyText = Value();
    readonly Button showSerial = new() { Content = "Show", Padding = new(8, 2, 8, 2), Margin = new(8, 0, 0, 0) };
    readonly Button checkWarranty = new() { Content = "Check warranty", Padding = new(10, 4, 10, 4), Margin = new(0, 6, 8, 0) };
    readonly Button openSupport = new() { Content = "Open support page", Padding = new(10, 4, 10, 4), Margin = new(0, 6, 0, 0) };
    readonly LenovoMachine machine;
    string serialCache;
    bool serialShown, checking;

#if DEBUG
    internal Func<string> SerialReaderForVerification;
    internal HttpMessageHandler WarrantyHandlerForVerification;
    internal Func<string, string, string[], int> ChooseForVerification;
    internal Action<Uri> OpenUrlForVerification;
    internal bool? ChinaForVerification;
    internal string SerialTextForVerification => serialText.Text;
    internal string WarrantyTextForVerification => warrantyText.Text;
    internal Task ShowSerialForVerificationAsync() => ToggleSerialAsync();
    internal Task CheckWarrantyForVerificationAsync() => CheckWarrantyAsync();
    internal void OpenSupportForVerification() => OpenSupportPage();
#endif

    internal LaptopAbout()
    {
        Margin = new(0, 0, 0, 10);
        AutomationProperties.SetName(this, "About this laptop");
        Children.Add(new TextBlock { Text = "About this laptop", FontWeight = FontWeights.SemiBold, Margin = new(0, 6, 0, 6) });

        machine = LenovoMachine.Read();
        makerText.Text = OrDash(machine.Maker);
        modelText.Text = OrDash(machine.Model);
        typeText.Text = OrDash(machine.MachineType);
        serialText.Text = "Hidden";
        biosText.Text = FormatBios(machine.BiosVersion, machine.BiosDate);
        supportText.Text = "—";

        showSerial.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(showSerial, "Show serial number");
        showSerial.Click += (_, _) => _ = ToggleSerialAsync();
        var serialRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        serialRow.Children.Add(serialText);
        serialRow.Children.Add(showSerial);

        AddRow("Maker", makerText);
        AddRow("Model", modelText);
        AddRow("Machine type", typeText);
        AddRow("Serial number", serialRow);
        AddRow("BIOS", biosText);
        AddRow("Firmware supports", supportText);
        AddRow("Warranty", warrantyText);

        checkWarranty.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(checkWarranty, "Check warranty");
        checkWarranty.Click += (_, _) => _ = CheckWarrantyAsync();

        openSupport.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(openSupport, "Open support page");
        openSupport.Click += (_, _) => OpenSupportPage();

        var actions = new WrapPanel();
        actions.Children.Add(checkWarranty);
        actions.Children.Add(openSupport);
        Children.Add(actions);

        ShowSavedWarranty();
    }

    internal void UpdateCapabilities(LaptopInfo info)
    {
        if (info == null || !info.Supported) { supportText.Text = "—"; return; }
        var caps = new List<string>();
        if (info.Modes.Length > 0) caps.Add("Power modes (" + string.Join(", ", info.Modes.Select(LaptopClient.ModeName)) + ")");
        if (info.PresetsSupported) caps.Add("Custom presets");
        if (info.Features.Length > 0) caps.Add(info.Features.Length + " device switches");
        if (info.Keyboard?.Kind is { } kind) caps.Add("Keyboard (" + kind + ")");
        supportText.Text = caps.Count > 0 ? string.Join("; ", caps) : "—";
    }

    async Task ToggleSerialAsync()
    {
        if (serialShown)
        {
            serialShown = false;
            serialText.Text = "Hidden";
            showSerial.Content = "Show";
            AutomationProperties.SetName(showSerial, "Show serial number");
            return;
        }
        showSerial.IsEnabled = false;
        try
        {
            serialCache ??= await Task.Run(ReadSerialNumber);
            serialShown = true;
            serialText.Text = string.IsNullOrEmpty(serialCache) ? "Unavailable" : serialCache;
            showSerial.Content = "Hide";
            AutomationProperties.SetName(showSerial, "Hide serial number");
        }
        finally { showSerial.IsEnabled = true; }
    }

    async Task CheckWarrantyAsync()
    {
        if (checking) return;
        int choice = Choose(
            "Check warranty with Lenovo?",
            "Pathweft will send your laptop's serial number and machine type to Lenovo to look up its warranty dates.",
            "Check warranty", "Cancel");
        if (choice != 0) return;

        checking = true;
        checkWarranty.IsEnabled = false;
        warrantyText.Text = "Checking...";
        try
        {
            serialCache ??= await Task.Run(ReadSerialNumber);
            bool china = IsChinese();
            HttpMessageHandler handler = null;
#if DEBUG
            handler = WarrantyHandlerForVerification;
#endif
            var res = await LenovoWarranty.LookupAsync(serialCache, machine.MachineType, china, handler);
            if (res.Outcome == WarrantyOutcome.Found)
            {
                warrantyText.Text = FormatWarranty(res.Start, res.End);
                checkWarranty.Content = "Refresh warranty";
                ThermalsSettings.Set(
                    (ThermalsSettings.WarrantyStartKey, res.Start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""),
                    (ThermalsSettings.WarrantyEndKey, res.End?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""));
            }
            else
            {
                warrantyText.Text = res.Message;
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { } // shown, only not kept
        finally
        {
            checking = false;
            checkWarranty.IsEnabled = true;
        }
    }

    void OpenSupportPage()
    {
        var uri = LenovoWarranty.SupportPageUri(machine.MachineType, IsChinese());
#if DEBUG
        if (OpenUrlForVerification != null) { OpenUrlForVerification(uri); return; }
#endif
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { warrantyText.Text = ex.Message; }
    }

    void ShowSavedWarranty()
    {
        var s = ThermalsSettings.Read();
        DateTime? start = ParseIso(s.WarrantyStart), end = ParseIso(s.WarrantyEnd);
        if (start != null || end != null)
        {
            warrantyText.Text = FormatWarranty(start, end);
            checkWarranty.Content = "Refresh warranty";
        }
        else
        {
            warrantyText.Text = "Not checked";
        }
    }

    bool IsChinese()
    {
#if DEBUG
        if (ChinaForVerification.HasValue) return ChinaForVerification.Value;
#endif
        return LenovoWarranty.IsChineseMachine(machine.Model);
    }

    int Choose(string question, string detail, params string[] buttons)
    {
#if DEBUG
        if (ChooseForVerification != null) return ChooseForVerification(question, detail, buttons);
#endif
        return PromptDialog.Choose(Window.GetWindow(this), question, detail, buttons);
    }

    /// Reads the serial number from Win32_BIOS on demand only; never logged or persisted (LN-24).
    string ReadSerialNumber()
    {
#if DEBUG
        if (SerialReaderForVerification != null) return SerialReaderForVerification();
#endif
        try
        {
            using var search = new ManagementObjectSearcher(@"root\cimv2", "SELECT SerialNumber FROM Win32_BIOS");
            foreach (ManagementObject row in search.Get())
                using (row)
                {
                    if (row["SerialNumber"] is string s && !string.IsNullOrWhiteSpace(s)) return s.Trim();
                }
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        return "";
    }

    void AddRow(string label, UIElement value)
    {
        var row = new Grid { Margin = new(0, 2, 0, 3) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(150) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        l.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Grid.SetColumn(value, 1);
        row.Children.Add(l);
        row.Children.Add(value);
        Children.Add(row);
    }

    static TextBlock Value() => new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    static string OrDash(string s) => string.IsNullOrWhiteSpace(s) ? "—" : s;
    static string FormatBios(string version, string date) =>
        string.IsNullOrWhiteSpace(version) ? "—" : string.IsNullOrWhiteSpace(date) ? version : $"{version} ({date})";
    static DateTime? ParseIso(string s) =>
        !string.IsNullOrWhiteSpace(s) && DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    static string FormatWarranty(DateTime? start, DateTime? end)
    {
        string range = (start, end) switch
        {
            (DateTime s, DateTime e) => $"{s:yyyy-MM-dd} to {e:yyyy-MM-dd}",
            (DateTime s, null) => $"From {s:yyyy-MM-dd}",
            (null, DateTime e) => $"Until {e:yyyy-MM-dd}",
            _ => "—",
        };
        if (end is DateTime endDate)
        {
            int days = (endDate.Date - DateTime.Today).Days;
            range += days > 1 ? $" (active, {days} days left)" : days >= 0 ? " (active, ends " + (days == 0 ? "today)" : "tomorrow)") : " (expired)";
        }
        return range;
    }
}
