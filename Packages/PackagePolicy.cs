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

    // Issue 126: a missing file is the only "no forks" case. A file that exists but cannot be read or parsed
    // throws ForkPolicyUnreadableException, so callers hold installs and updates instead of treating it as empty.
    internal static ForkEntry[] LoadForks(string profileDir = null)
    {
        string path = ForksPath(profileDir);
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return []; }
        catch (UnauthorizedAccessException ex) { throw new ForkPolicyUnreadableException("access was denied", ex); }
        catch (IOException ex) { throw new ForkPolicyUnreadableException("the file is locked", ex); }
        try
        {
            return JsonSerializer.Deserialize<ForkEntry[]>(text, JsonOpts)
                ?? throw new ForkPolicyUnreadableException("it is damaged");
        }
        catch (JsonException ex) { throw new ForkPolicyUnreadableException("it is damaged", ex); }
    }

    // Display-only callers: [] plus the problem to show in the warning banner ("" when readable).
    internal static ForkEntry[] TryLoadForks(out string problem, string profileDir = null)
    {
        try { var forks = LoadForks(profileDir); problem = ""; return forks; }
        catch (ForkPolicyUnreadableException ex) { problem = ex.Message; return []; }
    }

    static readonly object forksWrite = new();

    internal static void SaveForks(IEnumerable<ForkEntry> forks, string profileDir = null)
    {
        string path = ForksPath(profileDir);
        lock (forksWrite) WriteAtomic(path, JsonSerializer.Serialize(forks.ToArray(), JsonOpts));
    }

    /// Audit issue 139: reloads the stored list, applies only this change and saves it, so a fork added meanwhile (the
    /// automatic check's detection, another window) is kept. Throws ForkPolicyUnreadableException when it can't be read;
    /// returns the list as saved (or as read when the change made none).
    internal static ForkEntry[] UpdateForks(Func<List<ForkEntry>, bool> change, string profileDir = null)
    {
        lock (forksWrite)
        {
            var forks = LoadForks(profileDir).ToList();
            if (change(forks)) WriteAtomic(ForksPath(profileDir), JsonSerializer.Serialize(forks.ToArray(), JsonOpts));
            return [.. forks];
        }
    }

    /// Display callers: the list, or [] when it can't be read. Every update gate uses TryLoadIgnores and holds instead.
    internal static IgnoreEntry[] LoadIgnores(string profileDir = null, DateTime? utcNow = null) => TryLoadIgnores(out _, profileDir, utcNow);

    /// Audit issue 140: unattended updates hold when the ignore list exists but can't be read ("" when readable or absent).
    internal static IgnoreEntry[] TryLoadIgnores(out string problem, string profileDir = null, DateTime? utcNow = null)
    {
        problem = "";
        // Audit issue 140: read directly, as LoadForks does; only a missing file or folder means "no list". Every entry
        // must be complete: a known kind, a package, a version to skip or a date to pause until.
        try
        {
            if (ReadPolicy(IgnoresPath(profileDir)) is not { } text) return [];
            var all = JsonSerializer.Deserialize<IgnoreEntry[]>(text, JsonOpts);
            if (all == null || all.Any(e => e == null || string.IsNullOrWhiteSpace(e.PackageId) || e.SkippedVersion == null || !Enum.IsDefined(e.Manager) || !Enum.IsDefined(e.Kind)
                || e.Kind == IgnoreKind.PauseUntil && e.PauseUntilUtc == null || e.Kind == IgnoreKind.SkipVersion && string.IsNullOrWhiteSpace(e.SkippedVersion)))
                throw new JsonException("an entry is incomplete");
            var now = utcNow ?? DateTime.UtcNow;
            return all.Where(e => !e.IsExpired(now)).ToArray();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException) { problem = "the ignored updates list can't be read"; return []; }
    }

    internal static Dictionary<string, PackageOperationOptions> TryLoadOptions(out string problem, string profileDir = null)
    {
        problem = "";
        try
        {
            if (ReadPolicy(OptionsPath(profileDir)) is not { } text) return new(StringComparer.OrdinalIgnoreCase);
            var dict = JsonSerializer.Deserialize<Dictionary<string, PackageOperationOptions>>(text, JsonOpts);
            if (dict == null || dict.Values.Any(o => o == null || o.Version == null || o.Source == null || o.Location == null || o.MatchName == null)) throw new JsonException("an entry is incomplete");
            return new(dict, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException) { problem = "the saved package options can't be read"; return new(StringComparer.OrdinalIgnoreCase); }
    }

    /// The file's text, or null only when the file (or its folder) doesn't exist; anything else throws.
    static string ReadPolicy(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    static readonly object ignoresWrite = new();

    internal static void SaveIgnores(IEnumerable<IgnoreEntry> ignores, string profileDir = null)
    {
        string path = IgnoresPath(profileDir);
        lock (ignoresWrite) WriteAtomic(path, JsonSerializer.Serialize(ignores.ToArray(), JsonOpts));
    }

    /// Audit issue 152: every edit of the ignore list reads it strictly first. When it can't be read, nothing is written
    /// (the file stays as it is) and the problem says why; otherwise only this change is applied to the list as stored now.
    internal static IgnoreEntry[] UpdateIgnores(Func<List<IgnoreEntry>, bool> change, out string problem, string profileDir = null)
    {
        lock (ignoresWrite)
        {
            var list = TryLoadIgnores(out problem, profileDir).ToList();
            if (problem.Length > 0) return null;
            if (change(list)) WriteAtomic(IgnoresPath(profileDir), JsonSerializer.Serialize(list.ToArray(), JsonOpts));
            return [.. list];
        }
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

// Issue 126: the fork list exists but cannot be read; the message is path-free and shown to the owner.
internal sealed class ForkPolicyUnreadableException : Exception
{
    internal string Reason { get; }
    internal ForkPolicyUnreadableException(string reason, Exception inner = null)
        : base($"your fork list can't be read ({reason})", inner) => Reason = reason;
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

    // Issue 126: load the profile's stored forks and ignores and apply Check; an unreadable fork list holds
    // installs and updates (uninstall and other kinds run as before, without fork protection to apply).
    internal static PackageGateDecision CheckStored(
        PackageManagerId manager,
        string packageId,
        string targetVersion,
        string installLocation,
        PackageOperationKind operation,
        string profileDir = null,
        DateTime? utcNow = null)
    {
        ForkEntry[] forks;
        try { forks = PackagePolicyStore.LoadForks(profileDir); }
        catch (ForkPolicyUnreadableException ex)
        {
            if (operation is PackageOperationKind.Install or PackageOperationKind.Update)
                return new(false, PackageOperationOutcome.BlockedFork, UnreadableMessage(ex.Reason), false);
            forks = [];
        }
        // Audit issue 140: an ignore list that can't be read holds every update, attended or not, with the reason.
        var ignores = PackagePolicyStore.TryLoadIgnores(out string ignoreProblem, profileDir, utcNow);
        if (ignoreProblem.Length > 0 && operation == PackageOperationKind.Update)
            return new(false, PackageOperationOutcome.BlockedIgnored, $"Not run: {ignoreProblem}. Updates wait until it can be read; nothing was changed.", false);
        return Check(manager, packageId, targetVersion, installLocation, operation, forks, ignores, utcNow);
    }

    internal static string UnreadableMessage(string reason) =>
        $"Not run: your fork list can't be read ({reason}). Installs and updates wait until it can be read; nothing was changed.";
}
