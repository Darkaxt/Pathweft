// LN-25 (docs/LENOVO.md): publishes fan speeds and battery temperature once a second to HWiNFO64's custom sensors
// under HKCU\<root>\Sensors\Custom\Pathweft\<Fan0..|Temp0>, only when HKCU\<root> exists. Switching off, closing
// Pathweft, and the next start after a crash remove only the Pathweft key.
// Ported from Lenovo Legion Toolkit (ab16eb1b, Lib/Integrations/HWiNFOIntegration.cs).
using System.Globalization;
using System.IO;
using Microsoft.Win32;

namespace FileExplorer.Thermals;

internal sealed class HwinfoPublisher : IDisposable
{
    internal const string DefaultRoot = @"Software\HWiNFO64";
    const string CustomPath = @"Sensors\Custom";
    const string GroupName = "Pathweft";
    const int IntervalMs = 1000;

    readonly string root;
    long nextWrite;
    bool written;
    bool namesWritten;

    internal HwinfoPublisher(string rootPath = null)
    {
        if (!string.IsNullOrEmpty(rootPath)) { root = rootPath; return; }
#if DEBUG
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_PIPE")))
        {
            root = @"Software\Pathweft\Tests\hwinfo-isolated-" + Guid.NewGuid().ToString("N");
            return;
        }
#endif
        root = DefaultRoot;
    }

    internal string GroupKeyPath => $@"{root}\{CustomPath}\{GroupName}";

    /// Writes fan speeds and battery temperature once a second while enabled and HKCU\<root> exists.
    internal void Update(long now, bool enabled, HardwareFan[] fans, double? batteryTempC)
    {
        if (!enabled)
        {
            if (written) Clear();
            nextWrite = 0;
            return;
        }
        if (now < nextWrite) return;
        nextWrite = now + IntervalMs;
        if (!RootExists()) return;

        try
        {
            if (fans != null)
            {
                int index = 0;
                foreach (var fan in fans)
                {
                    if (fan.Rpm is not double rpm || rpm < 0) continue;
                    string name = string.IsNullOrWhiteSpace(fan.Name) ? $"Fan {index}" : fan.Name;
                    WriteSensor("Fan", index, name, (int)Math.Round(rpm), RegistryValueKind.DWord);
                    index++;
                }
            }
            string tempText = batteryTempC.HasValue
                ? batteryTempC.Value.ToString("0.0", CultureInfo.InvariantCulture)
                : string.Empty;
            WriteSensor("Temp", 0, "Battery Temperature", tempText, RegistryValueKind.String);
            written = true;
            namesWritten = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
    }

    /// Removes only HKCU\<root>\Sensors\Custom\Pathweft, leaving other custom sensor groups untouched.
    internal void Clear()
    {
        written = false;
        namesWritten = false;
        nextWrite = 0;
        try
        {
            using var custom = Registry.CurrentUser.OpenSubKey($@"{root}\{CustomPath}", writable: true);
            custom?.DeleteSubKeyTree(GroupName, throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
    }

    public void Dispose() => Clear();

    bool RootExists()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(root, writable: false);
            return key != null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return false; }
    }

    void WriteSensor(string type, int index, string name, object value, RegistryValueKind kind)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"{GroupKeyPath}\{type}{index}");
        if (key == null) return;
        key.SetValue("Value", value, kind);
        if (!namesWritten || key.GetValue("Name") == null)
            key.SetValue("Name", name, RegistryValueKind.String);
    }
}
