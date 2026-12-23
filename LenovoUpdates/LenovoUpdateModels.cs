using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FileExplorer;

// LN-19..LN-22 (docs/LENOVO.md): Lenovo driver and firmware update models, machine facts and catalogue interface.
// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit, ab16eb1b).

internal enum LenovoOs
{
    Windows10,
    Windows11,
}

internal enum LenovoPackageState
{
    None,          // Support site: no detection rules; version only
    Update,        // Dependencies satisfied and install needed
    NotApplicable, // Installed or dependencies not satisfied
    Unknown,       // Can't tell (unknown rule, _ExternalDetection, or missing dependencies)
}

internal enum LenovoRebootType
{
    NotRequired = 0,
    Forced = 1,
    Requested = 3,
    Delayed = 4,
    Bios = 5,
}

internal enum LenovoCatalogErrorKind
{
    NotFound,
    NoConnection,
    Unreadable,
}

internal sealed class LenovoCatalogException(LenovoCatalogErrorKind kind, string message, Exception inner = null)
    : Exception(message, inner)
{
    internal LenovoCatalogErrorKind Kind { get; } = kind;
}

internal sealed record LenovoPackage(
    string Id,
    string Title,
    string Description,
    string Version,
    string Category,
    string FileName,
    string FileSize,
    long FileSizeBytes,
    string FileSha256,
    DateTime ReleaseDate,
    string ReadmeUrl,
    string FileUrl,
    LenovoPackageState State,
    LenovoRebootType Reboot,
    string Source)
{
    internal bool HasChecksum => !string.IsNullOrWhiteSpace(FileSha256);

    internal bool IsBiosOrFirmware =>
        Reboot == LenovoRebootType.Bios
        || Category.Contains("BIOS", StringComparison.OrdinalIgnoreCase)
        || Category.Contains("UEFI", StringComparison.OrdinalIgnoreCase)
        || Category.Contains("Firmware", StringComparison.OrdinalIgnoreCase)
        || Title.Contains("BIOS", StringComparison.OrdinalIgnoreCase)
        || Title.Contains("Firmware", StringComparison.OrdinalIgnoreCase);

    /// Something Windows can start; the support site also has archives and documents.
    internal bool IsInstaller => System.IO.Path.GetExtension(FileName).ToLowerInvariant() is ".exe" or ".msi";

    internal string HideKey => $"{Source}:{Id}:{Version}";
}

internal sealed record LenovoCatalogResult(LenovoPackage[] Packages, int SkippedCount, string Source);

internal sealed record LenovoDriverInfo(string DeviceId, string HardwareId, Version Version, DateTime? Date);

/// Drivers is null when Windows did not give the list: every rule about drivers is then Can't tell.
internal sealed record LenovoMachineFacts(
    LenovoOs Os,
    int WindowsBuild,
    int CpuAddressWidth,
    string BiosPrefix,
    int? BiosVersion,
    LenovoDriverInfo[] Drivers,
    Func<string, bool> RegistryKeyExists,
    Func<string, string, (bool Exists, string Value)> RegistryGetValue)
{
    static readonly Regex BiosPrefixRx = new(@"^[A-Z0-9]{4}", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex BiosVersionRx = new(@"[0-9]{2}", RegexOptions.Compiled);

    internal static LenovoOs CurrentOs => Environment.OSVersion.Version.Build >= 22000 ? LenovoOs.Windows11 : LenovoOs.Windows10;

    internal static (string Prefix, int? Version) ParseBios(string bios)
    {
        if (string.IsNullOrWhiteSpace(bios)) return (null, null);
        bios = bios.Trim().Split(' ', '(')[0]; // the registry adds another version in brackets: N32ETA1W (1.61 )
        var p = BiosPrefixRx.Match(bios);
        // After the prefix: a ThinkPad's prefix has digits of its own (N32E T75W is version 75, not 32).
        var v = p.Success ? BiosVersionRx.Match(bios, p.Length) : Match.Empty;
        if (!v.Success || !int.TryParse(v.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num))
            return (null, null);
        return (p.Value.ToUpperInvariant(), num);
    }

    internal static LenovoMachineFacts ReadLive(LenovoMachine machine)
    {
        var (prefix, biosVer) = ParseBios(machine?.BiosVersion);
        return new LenovoMachineFacts(
            CurrentOs,
            Environment.OSVersion.Version.Build,
            Environment.Is64BitOperatingSystem ? 64 : 32,
            prefix,
            biosVer,
            ReadSignedDrivers(),
            LiveRegistryKeyExists,
            LiveRegistryGetValue);
    }

    static LenovoDriverInfo[] ReadSignedDrivers()
    {
        var list = new List<LenovoDriverInfo>();
        try
        {
            var wmi = MaintenanceSecurity.Wmi.Query(@"root\CIMV2", "SELECT DeviceID, HardWareID, DriverVersion, DriverDate FROM Win32_PnPSignedDriver");
            foreach (var item in wmi.Items)
            {
                string devId = wmi.Get(item, "DeviceID") as string ?? "";
                string hwId = wmi.Get(item, "HardWareID") as string ?? "";
                if (devId.Length == 0 && hwId.Length == 0) continue;
                string verText = wmi.Get(item, "DriverVersion") as string;
                Version ver = Version.TryParse(verText, out var parsed) ? parsed : null;
                DateTime? date = ParseWmiDate(wmi.Get(item, "DriverDate") as string);
                list.Add(new LenovoDriverInfo(devId, hwId, ver, date));
            }
        }
        catch (Exception)
        {
            return null;
        }
        return [.. list];
    }

    static DateTime? ParseWmiDate(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length < 8) return null;
        if (DateTime.TryParseExact(text[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d;
        return null;
    }

    static RegistryKey OpenHive(string hive) => hive?.ToUpperInvariant() switch
    {
        "HKEY_LOCAL_MACHINE" or "HKLM" => Registry.LocalMachine,
        "HKEY_CURRENT_USER" or "HKCU" => Registry.CurrentUser,
        "HKEY_CLASSES_ROOT" or "HKCR" => Registry.ClassesRoot,
        "HKEY_USERS" or "HKU" => Registry.Users,
        _ => null,
    };

    static (RegistryKey Root, string SubPath) SplitRegPath(string fullKey)
    {
        if (string.IsNullOrWhiteSpace(fullKey)) return (null, null);
        int slash = fullKey.IndexOf('\\');
        if (slash <= 0 || slash >= fullKey.Length - 1) return (null, null);
        return (OpenHive(fullKey[..slash]), fullKey[(slash + 1)..]);
    }

    static bool LiveRegistryKeyExists(string fullKey)
    {
        var (root, sub) = SplitRegPath(fullKey);
        if (root == null) return false;
        try
        {
            using var k = root.OpenSubKey(sub);
            return k != null;
        }
        catch (Exception) { return false; }
    }

    static (bool Exists, string Value) LiveRegistryGetValue(string fullKey, string name)
    {
        var (root, sub) = SplitRegPath(fullKey);
        if (root == null || string.IsNullOrEmpty(name)) return (false, null);
        try
        {
            using var k = root.OpenSubKey(sub);
            if (k == null) return (false, null);
            object val = k.GetValue(name);
            return val == null ? (false, null) : (true, Convert.ToString(val, CultureInfo.InvariantCulture) ?? "");
        }
        catch (Exception) { return (false, null); }
    }
}

internal interface ILenovoCatalogSource
{
    string Name { get; }
    Task<LenovoCatalogResult> GetPackagesAsync(
        string machineType,
        LenovoOs os,
        LenovoMachineFacts facts,
        IProgress<(int Done, int Total)> progress,
        CancellationToken cancel);
}
