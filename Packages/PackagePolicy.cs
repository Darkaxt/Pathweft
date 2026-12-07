using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileExplorer;

// MAINT-58, MAINT-59: My forks list, ignored updates, per-package options, and the single shared hard gate.
internal sealed record ForkEntry(
    string Manager, // "Any" or PackageManagerId name
    string PackageId = "",
    string InstallFolder = "",
    string Note = ""
);

internal enum IgnoreKind
{
    Permanent,
    SkipVersion,
    PauseUntil,
}

internal sealed record IgnoreEntry(
    PackageManagerId Manager,
    string PackageId,
    IgnoreKind Kind,
    string SkippedVersion = "",
    DateTime? PauseUntilUtc = null
)
{
    internal bool IsExpired(DateTime utcNow) => Kind == IgnoreKind.PauseUntil && PauseUntilUtc.HasValue && utcNow >= PauseUntilUtc.Value;

    internal bool Covers(string targetVersion, DateTime utcNow) => Kind switch
    {
        IgnoreKind.Permanent => true,
        IgnoreKind.SkipVersion => !string.IsNullOrWhiteSpace(SkippedVersion) && string.Equals(SkippedVersion.Trim(), (targetVersion ?? "").Trim(), StringComparison.OrdinalIgnoreCase),
        IgnoreKind.PauseUntil => PauseUntilUtc.HasValue && utcNow < PauseUntilUtc.Value,
        _ => false,
    };

    internal string Summary => Kind switch
    {
        IgnoreKind.Permanent => "All updates ignored",
        IgnoreKind.SkipVersion => $"Skip version {SkippedVersion}",
        IgnoreKind.PauseUntil => PauseUntilUtc.HasValue ? $"Paused until {PauseUntilUtc.Value.ToLocalTime():yyyy-MM-dd}" : "Paused",
        _ => "",
    };
}

internal static class PackagePolicyStore
{
    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    internal static string ForksPath(string profileDir = null) => Path.Combine(profileDir ?? Settings.Dir, "packages-forks.json");
    internal static string IgnoresPath(string profileDir = null) => Path.Combine(profileDir ?? Settings.Dir, "packages-ignores.json");
    internal static string OptionsPath(string profileDir = null) => Path.Combine(profileDir ?? Settings.Dir, "packages-options.json");

    internal static ForkEntry[] LoadForks(string profileDir = null)
    {
        string path = ForksPath(profileDir);
        if (!File.Exists(path)) return [];
        try { return JsonSerializer.Deserialize<ForkEntry[]>(File.ReadAllText(path), JsonOpts) ?? []; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    internal static void SaveForks(IEnumerable<ForkEntry> forks, string profileDir = null)
    {
        string path = ForksPath(profileDir);
        WriteAtomic(path, JsonSerializer.Serialize(forks.ToArray(), JsonOpts));
    }

    internal static IgnoreEntry[] LoadIgnores(string profileDir = null, DateTime? utcNow = null)
    {
        string path = IgnoresPath(profileDir);
        if (!File.Exists(path)) return [];
        try
        {
            var all = JsonSerializer.Deserialize<IgnoreEntry[]>(File.ReadAllText(path), JsonOpts) ?? [];
            var now = utcNow ?? DateTime.UtcNow;
            return all.Where(e => !e.IsExpired(now)).ToArray();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    internal static void SaveIgnores(IEnumerable<IgnoreEntry> ignores, string profileDir = null)
    {
        string path = IgnoresPath(profileDir);
        WriteAtomic(path, JsonSerializer.Serialize(ignores.ToArray(), JsonOpts));
    }

    internal static Dictionary<string, PackageOperationOptions> LoadOptions(string profileDir = null)
    {
        string path = OptionsPath(profileDir);
        if (!File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
        try
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, PackageOperationOptions>>(File.ReadAllText(path), JsonOpts);
            return dict != null ? new(dict, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    internal static void SaveOptions(IReadOnlyDictionary<string, PackageOperationOptions> options, string profileDir = null)
    {
        string path = OptionsPath(profileDir);
        WriteAtomic(path, JsonSerializer.Serialize(options, JsonOpts));
    }

    internal static string OptionKey(PackageManagerId manager, string packageId) => $"{manager}:{packageId}";

    static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }
}

internal sealed record PackageGateDecision(
    bool Allowed,
    PackageOperationOutcome Outcome,
    string Reason,
    bool IsFork
);

// Single shared hard gate (MAINT-59): invoked at (1) list building, (2) queue submission, (3) operation start including elevated worker.
internal static class PackageGate
{
    internal static bool MatchesFork(PackageManagerId manager, string packageId, string installLocation, IEnumerable<ForkEntry> forks)
    {
        foreach (var fork in forks)
        {
            bool managerMatch = string.IsNullOrWhiteSpace(fork.Manager)
                || fork.Manager.Equals("Any", StringComparison.OrdinalIgnoreCase)
                || (PackageManagerNames.TryParse(fork.Manager, out var parsed) && parsed == manager);
            if (!managerMatch) continue;

            if (!string.IsNullOrWhiteSpace(fork.PackageId)
                && !string.IsNullOrWhiteSpace(packageId)
                && string.Equals(fork.PackageId.Trim(), packageId.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;

            if (!string.IsNullOrWhiteSpace(fork.InstallFolder)
                && !string.IsNullOrWhiteSpace(installLocation)
                && Path.IsPathFullyQualified(fork.InstallFolder)
                && Path.IsPathFullyQualified(installLocation)
                && MaintenanceApps.Inside(installLocation, fork.InstallFolder))
                return true;
        }
        return false;
    }

    internal static bool IsIgnored(PackageManagerId manager, string packageId, string targetVersion, IEnumerable<IgnoreEntry> ignores, DateTime utcNow)
    {
        foreach (var ignore in ignores)
        {
            if (ignore.Manager != manager) continue;
            if (!string.Equals(ignore.PackageId, packageId, StringComparison.OrdinalIgnoreCase)) continue;
            if (ignore.Covers(targetVersion, utcNow)) return true;
        }
        return false;
    }

    internal static bool IsUpdateHidden(PackageEntry entry, IEnumerable<ForkEntry> forks, IEnumerable<IgnoreEntry> ignores, DateTime? utcNow = null)
    {
        if (entry.IsNativePinned || entry.IsNonCratesCargo) return true;
        if (MatchesFork(entry.Manager, entry.Id, entry.InstallLocation, forks)) return true;
        if (IsIgnored(entry.Manager, entry.Id, entry.NewVersion, ignores, utcNow ?? DateTime.UtcNow)) return true;
        return false;
    }

    internal static PackageGateDecision Check(
        PackageManagerId manager,
        string packageId,
        string targetVersion,
        string installLocation,
        PackageOperationKind operation,
        IEnumerable<ForkEntry> forks,
        IEnumerable<IgnoreEntry> ignores,
        DateTime? utcNow = null)
    {
        bool isFork = MatchesFork(manager, packageId, installLocation, forks);
        if (isFork && operation is PackageOperationKind.Install or PackageOperationKind.Update)
            return new(false, PackageOperationOutcome.BlockedFork, "Not run: marked as your fork", true);

        if (operation == PackageOperationKind.Update && IsIgnored(manager, packageId, targetVersion, ignores, utcNow ?? DateTime.UtcNow))
            return new(false, PackageOperationOutcome.BlockedIgnored, "Not run: updates ignored", isFork);

        return new(true, PackageOperationOutcome.Succeeded, "", isFork);
    }
}
