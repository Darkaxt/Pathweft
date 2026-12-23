using System.Globalization;
using System.Text;

namespace FileExplorer;

internal enum PackageManagerId
{
    WinGet,
    Scoop,
    Chocolatey,
    Npm,
    Pip,
    Cargo,
    DotNetTool,
    PowerShell5,
    PowerShell7,
}

internal enum PackageOperationKind
{
    Install,
    Update,
    Uninstall,
}

internal enum PackageScope
{
    Default,
    User,
    Machine,
}

internal enum PackageArch
{
    Default,
    X86,
    X64,
    Arm64,
}

internal enum PackageManagerState
{
    Ready,
    NotFound,
    Disabled,
}

internal sealed record PackageCapabilities(
    bool SupportsScope = false,
    bool SupportsArch = false,
    bool SupportsInteractive = false,
    bool SupportsSkipHash = false,
    bool SupportsPrerelease = false,
    bool SupportsVersions = false,
    bool SupportsAdmin = true,
    bool SupportsCustomVersion = true,
    PackageArch[] SupportedArches = null
);

internal sealed record PackageManagerStatus(
    PackageManagerId Id,
    string DisplayName,
    PackageManagerState State,
    string Version = "",
    string ExecutablePath = "",
    string[] Sources = null,
    string Error = ""
)
{
    internal string[] SourceList => Sources ?? [];
}

internal sealed record PackageEntry(
    PackageManagerId Manager,
    string Id,
    string Name,
    string Version,
    string NewVersion = "",
    string Source = "",
    string Scope = "",
    string Publisher = "",
    long? Bytes = null,
    string InstalledDate = "",
    string InstallLocation = "",
    bool IsGlobal = false,
    bool IsNativePinned = false,
    bool IsNonCratesCargo = false,
    bool IsTruncatedId = false,
    string AttachedAppId = "",
    InstalledApp DesktopApp = null,
    string Description = "",
    string ExplicitOnlyReason = ""
)
{
    internal string Key => $"{Manager}:{Id.ToLowerInvariant()}";
    internal string ManagerName => PackageManagerNames.Display(Manager);
    internal string SourceDisplay => Source.Length > 0 && !Source.Equals(ManagerName, StringComparison.OrdinalIgnoreCase)
        ? $"{ManagerName} ({Source})"
        : ManagerName;
}

internal sealed record PackageDetails(
    string Id,
    PackageManagerId Manager,
    string Source = "",
    string Name = "",
    string Description = "",
    string Homepage = "",
    string Publisher = "",
    string Author = "",
    string License = "",
    string InstalledVersion = "",
    string AvailableVersion = "",
    string InstallerType = "",
    string InstallerUrl = "",
    string InstallerHash = "",
    string ReleaseNotesUrl = "",
    string[] Dependencies = null
)
{
    internal static string OrMissing(string value) => string.IsNullOrWhiteSpace(value) ? "Not available" : value.Trim();

    // MAINT-82: a Discover result's version is the package's version, not an installed one.
    internal string FormatText(string desktopExtra = "", bool installed = true)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Description: {OrMissing(Description)}");
        sb.AppendLine($"Homepage: {OrMissing(Homepage)}");
        sb.AppendLine($"Publisher: {OrMissing(Publisher)}");
        sb.AppendLine($"Author: {OrMissing(Author)}");
        sb.AppendLine($"Licence: {OrMissing(License)}");
        sb.AppendLine($"ID: {OrMissing(Id)}");
        sb.AppendLine($"Manager: {PackageManagerNames.Display(Manager)}");
        sb.AppendLine($"Source: {OrMissing(Source)}");
        sb.AppendLine($"{(installed ? "Installed version" : "Version")}: {OrMissing(InstalledVersion)}");
        sb.AppendLine($"Available version: {OrMissing(AvailableVersion)}");
        sb.AppendLine($"Installer type: {OrMissing(InstallerType)}");
        sb.AppendLine($"Installer URL: {OrMissing(InstallerUrl)}");
        sb.AppendLine($"Installer hash: {OrMissing(InstallerHash)}");
        sb.AppendLine($"Release notes: {OrMissing(ReleaseNotesUrl)}");
        sb.Append($"Dependencies: {(Dependencies is { Length: > 0 } deps ? string.Join(", ", deps) : "Not available")}");
        if (!string.IsNullOrWhiteSpace(desktopExtra))
        {
            sb.AppendLine();
            sb.Append(desktopExtra.Trim());
        }
        return sb.ToString();
    }
}

internal sealed record PackageOperationOptions(
    PackageScope Scope = PackageScope.Default,
    string Version = "",
    PackageArch Architecture = PackageArch.Default,
    bool RunAsAdministrator = false,
    bool Interactive = false,
    bool SkipHashCheck = false,
    bool IncludePrerelease = false,
    string Source = "",
    string Location = "",
    // MAINT-77: WinGet finds the installed app by its exact name when it cannot by its ID.
    string MatchName = ""
);

internal sealed record PackageListResult(
    PackageManagerId Manager,
    PackageEntry[] Entries,
    bool Incomplete = false,
    string Warning = ""
);

internal enum PackageOperationOutcome
{
    Succeeded,
    Failed,
    Cancelled,
    RestartRequired,
    InstallerBusy,
    BlockedFork,
    BlockedIgnored,
    AdminCancelled,
    NeedsAdmin,
}

internal sealed record PackageOperationResult(
    PackageOperationOutcome Outcome,
    int ExitCode,
    string Message,
    string Output = "",
    bool RetryAsAdmin = false,
    bool RetryInteractive = false,
    bool RetrySkipHash = false,
    PackageResolution Resolution = PackageResolution.None
);

// MAINT-71: a fix the queue can offer for a known failure.
internal enum PackageResolution
{
    None,
    Reinstall,
    ChooseLocation,
    // MAINT-74: a failed update left the app uninstalled; install the new version.
    InstallMissing,
    // MAINT-75: the app is running; close it, update and reopen it, or update when it closes.
    AppInUse,
    // MAINT-77: WinGet could not find the installed app by its ID; the queue retries by its name.
    MatchByName,
}

// MAINT-75: what an update does about the package's running app.
internal enum PackageAppAction
{
    None,
    CloseAndReopen,
    WaitForClose,
}

internal static class PackageManagerNames
{
    internal static readonly PackageManagerId[] All =
    [
        PackageManagerId.WinGet,
        PackageManagerId.Scoop,
        PackageManagerId.Chocolatey,
        PackageManagerId.Npm,
        PackageManagerId.Pip,
        PackageManagerId.Cargo,
        PackageManagerId.DotNetTool,
        PackageManagerId.PowerShell5,
        PackageManagerId.PowerShell7,
    ];

    internal static string Display(PackageManagerId id) => id switch
    {
        PackageManagerId.WinGet => "WinGet",
        PackageManagerId.Scoop => "Scoop",
        PackageManagerId.Chocolatey => "Chocolatey",
        PackageManagerId.Npm => "npm",
        PackageManagerId.Pip => "pip",
        PackageManagerId.Cargo => "Cargo",
        PackageManagerId.DotNetTool => ".NET Tool",
        PackageManagerId.PowerShell5 => "PowerShell 5",
        PackageManagerId.PowerShell7 => "PowerShell 7",
        _ => id.ToString(),
    };

    internal static bool TryParse(string text, out PackageManagerId id)
    {
        if (Enum.TryParse(text, true, out id) && Enum.IsDefined(id)) return true;
        id = (text ?? "").Trim().ToLowerInvariant() switch
        {
            "winget" => PackageManagerId.WinGet,
            "scoop" => PackageManagerId.Scoop,
            "chocolatey" or "choco" => PackageManagerId.Chocolatey,
            "npm" => PackageManagerId.Npm,
            "pip" => PackageManagerId.Pip,
            "cargo" => PackageManagerId.Cargo,
            "dotnet" or "dotnet-tool" or ".net tool" => PackageManagerId.DotNetTool,
            "powershell" or "powershell5" or "powershell 5" or "winps" => PackageManagerId.PowerShell5,
            "powershell7" or "powershell 7" or "pwsh" => PackageManagerId.PowerShell7,
            _ => (PackageManagerId)(-1),
        };
        return Enum.IsDefined(id);
    }
}

// Numeric version comparison with unknown/empty values always sorted last (MAINT-51).
internal static class PackageVersionComparer
{
    internal static bool IsUnknown(string v) =>
        string.IsNullOrWhiteSpace(v)
        || v.Equals("unknown", StringComparison.OrdinalIgnoreCase)
        || v.Equals("n/a", StringComparison.OrdinalIgnoreCase)
        || v.Equals("latest", StringComparison.OrdinalIgnoreCase)
        || v.StartsWith("<", StringComparison.Ordinal);

    internal static int Compare(string a, string b, bool descending = false)
    {
        bool ua = IsUnknown(a), ub = IsUnknown(b);
        if (ua && ub) return 0;
        if (ua) return 1; // unknowns always last
        if (ub) return -1;
        int cmp = CompareKnown(a.Trim(), b.Trim());
        return descending ? -cmp : cmp;
    }

    internal static int CompareKnown(string a, string b)
    {
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return 0;
        string cleanA = a.TrimStart('v', 'V'), cleanB = b.TrimStart('v', 'V');
        int dashA = cleanA.IndexOf('-'), dashB = cleanB.IndexOf('-');
        string coreA = dashA >= 0 ? cleanA[..dashA] : cleanA;
        string coreB = dashB >= 0 ? cleanB[..dashB] : cleanB;
        int plusA = coreA.IndexOf('+'), plusB = coreB.IndexOf('+');
        if (plusA >= 0) coreA = coreA[..plusA];
        if (plusB >= 0) coreB = coreB[..plusB];

        string[] partsA = coreA.Split('.', StringSplitOptions.RemoveEmptyEntries);
        string[] partsB = coreB.Split('.', StringSplitOptions.RemoveEmptyEntries);
        int max = Math.Max(partsA.Length, partsB.Length);
        for (int i = 0; i < max; i++)
        {
            string pa = i < partsA.Length ? partsA[i] : "0";
            string pb = i < partsB.Length ? partsB[i] : "0";
            bool na = long.TryParse(pa, NumberStyles.None, CultureInfo.InvariantCulture, out long va);
            bool nb = long.TryParse(pb, NumberStyles.None, CultureInfo.InvariantCulture, out long vb);
            int c = na && nb ? va.CompareTo(vb) : string.Compare(pa, pb, StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
        }
        // Release version > prerelease version (SemVer 2.0)
        if (dashA < 0 && dashB >= 0) return 1;
        if (dashA >= 0 && dashB < 0) return -1;
        if (dashA >= 0 && dashB >= 0)
            return string.Compare(cleanA[(dashA + 1)..], cleanB[(dashB + 1)..], StringComparison.OrdinalIgnoreCase);
        return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    internal static int CompareBytes(long? a, long? b, bool descending = false)
    {
        if (!a.HasValue && !b.HasValue) return 0;
        if (!a.HasValue) return 1; // unknowns always last
        if (!b.HasValue) return -1;
        int cmp = a.Value.CompareTo(b.Value);
        return descending ? -cmp : cmp;
    }
}
