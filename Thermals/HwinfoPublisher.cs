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
    string names;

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

        var values = new List<(string Key, string Name, object Value, RegistryValueKind Kind)>();
        for (int i = 0; i < (fans?.Length ?? 0); i++)
            if (fans[i].Rpm is double rpm and >= 0)
                values.Add(("Fan" + i, string.IsNullOrWhiteSpace(fans[i].Name) ? $"Fan {i + 1}" : fans[i].Name, (int)Math.Round(rpm), RegistryValueKind.DWord));
        if (batteryTempC is double celsius)
            values.Add(("Temp0", "Battery Temperature", celsius.ToString("0.0", CultureInfo.InvariantCulture), RegistryValueKind.String));
        // A fan or battery that is gone must not stay in HWiNFO with its last value.
        string set = string.Join("\n", values.Select(v => v.Key + "=" + v.Name));
        if (set != names)
        {
            if (written) Clear();
            nextWrite = now + IntervalMs;
        }
        if (values.Count == 0) return;
        try
        {
            written = true;
            foreach (var v in values)
            {
                using var key = Registry.CurrentUser.CreateSubKey($@"{GroupKeyPath}\{v.Key}");
                key.SetValue("Value", v.Value, v.Kind);
                if (set != names) key.SetValue("Name", v.Name, RegistryValueKind.String);
            }
            names = set;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
    }

    /// Removes only HKCU\<root>\Sensors\Custom\Pathweft, leaving other custom sensor groups untouched.
    internal void Clear()
    {
        written = false;
        names = null;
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
}
