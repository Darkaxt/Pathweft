using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FileExplorer;

// MAINT-57: Typed, data-only package operation request for the elevated MaintenanceWorker.
// Never carries an executable path, command line or script. Unknown fields are rejected.
internal sealed partial class PackageOperationWorker
{
    internal sealed class Request
    {
        public string Manager { get; set; }
        public string PackageId { get; set; }
        public string Operation { get; set; }
        public string Scope { get; set; } = "Default";
        public string Version { get; set; } = "";
        public string Architecture { get; set; } = "Default";
        public bool Interactive { get; set; }
        public bool SkipHashCheck { get; set; }
        public bool IncludePrerelease { get; set; }
        public string Source { get; set; } = "";
        // MAINT-71: the folder WinGet installs into (--location), chosen by the owner.
        public string Location { get; set; } = "";
        // MAINT-77: the installed app's exact name, when WinGet cannot find it by its ID.
        public string MatchName { get; set; } = "";
        public string InstalledVersion { get; set; } = "";
        public string InstallLocation { get; set; } = "";
        // The version the update resolves to when Version is blank (the offered new version), so the
        // worker's ignore gate sees skip-version entries too. Gate input only; never put on the command line.
        public string TargetVersion { get; set; } = "";
    }

    static readonly JsonSerializerOptions StrictJson = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+\-]{0,79}$")]
    private static partial Regex VersionRegex();

    internal static Request ParseAndValidate(string json, out IPackageManagerAdapter adapter, out PackageOperationKind operation, out PackageOperationOptions options)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 16384)
            throw new ArgumentException("Package operation request is empty or too large.");

        Request req;
        try { req = JsonSerializer.Deserialize<Request>(json, StrictJson) ?? throw new ArgumentException("Missing package operation request."); }
        catch (JsonException ex) { throw new ArgumentException("Invalid or unknown field in package operation request: " + ex.Message); }

        if (!PackageManagerNames.TryParse(req.Manager, out var managerId))
            throw new ArgumentException("Unsupported package manager: " + req.Manager);

        adapter = PackageEngine.GetAdapter(managerId);
        if (string.IsNullOrWhiteSpace(req.PackageId) || !adapter.ValidatePackageId(req.PackageId))
            throw new ArgumentException("Invalid package identifier for " + adapter.DisplayName + ": " + req.PackageId);

        if (!Enum.TryParse(req.Operation, true, out operation) || !Enum.IsDefined(operation))
            throw new ArgumentException("Unsupported package operation: " + req.Operation);

        if (!Enum.TryParse(req.Scope ?? "Default", true, out PackageScope scope) || !Enum.IsDefined(scope))
            throw new ArgumentException("Unsupported scope: " + req.Scope);

        if (!Enum.TryParse(req.Architecture ?? "Default", true, out PackageArch arch) || !Enum.IsDefined(arch))
            throw new ArgumentException("Unsupported architecture: " + req.Architecture);

        string version = (req.Version ?? "").Trim();
        if (version.Length > 0 && !VersionRegex().IsMatch(version))
            throw new ArgumentException("Invalid version syntax: " + version);

        string installedVersion = (req.InstalledVersion ?? "").Trim();
        if (installedVersion.Length > 0 && !PackageVersionComparer.IsUnknown(installedVersion) && !VersionRegex().IsMatch(installedVersion))
            throw new ArgumentException("Invalid installed version syntax: " + installedVersion);

        string targetVersion = (req.TargetVersion ?? "").Trim();
        if (targetVersion.Length > 0 && !PackageVersionComparer.IsUnknown(targetVersion) && !VersionRegex().IsMatch(targetVersion))
            throw new ArgumentException("Invalid target version syntax: " + targetVersion);

        string source = (req.Source ?? "").Trim();
        if (source.Length > 0)
        {
            if (source.Length > 100 || source.IndexOfAny(['"', '\'', '&', '|', ';', '<', '>', '`', '\r', '\n', '\\', '/', ' ']) >= 0)
                throw new ArgumentException("Invalid source name: " + source);
            if (!adapter.DefaultSources.Contains(source, StringComparer.OrdinalIgnoreCase) && !source.Equals(adapter.DisplayName, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Unknown source '{source}' for {adapter.DisplayName}.");
        }

        string location = (req.Location ?? "").Trim();
        if (location.Length > 0 && (location.Length > 248 || !Path.IsPathFullyQualified(location) || location.IndexOfAny(['"', '\r', '\n', '\0']) >= 0))
            throw new ArgumentException("Invalid install folder: " + location);

        string matchName = (req.MatchName ?? "").Trim();
        if (matchName.Length > 0 && (matchName.Length > 200 || matchName.Any(c => char.IsControl(c) || c == '"')))
            throw new ArgumentException("Invalid package name: " + matchName);

        options = new(scope, version, arch, RunAsAdministrator: true, req.Interactive, req.SkipHashCheck, req.IncludePrerelease, source, location, matchName);
        return req;
    }

    internal static async Task<PackageOperationResult> ExecuteAsync(string requestJson, string profileDir, CancellationToken cancel)
    {
        var req = ParseAndValidate(requestJson, out var adapter, out var operation, out var options);

        // MAINT-57 & MAINT-59: Re-apply the fork and ignore hard gate in the worker from the profile's own files.
        var forks = PackagePolicyStore.LoadForks(profileDir);
        var ignores = PackagePolicyStore.LoadIgnores(profileDir);
        string gateVersion = !string.IsNullOrWhiteSpace(options.Version) ? options.Version : (req.TargetVersion ?? "").Trim();
        var gate = PackageGate.Check(adapter.Id, req.PackageId, gateVersion, req.InstallLocation, operation, forks, ignores);
        if (!gate.Allowed)
            return new(gate.Outcome, -1, gate.Reason);

        var runner = PackageRunner.Current;
        var status = await adapter.DetectAsync(runner, cancel).ConfigureAwait(false);
        if (status.State != PackageManagerState.Ready || string.IsNullOrWhiteSpace(status.ExecutablePath))
            throw new FileNotFoundException(adapter.DisplayName + " is not available on this computer.");

        var procReq = adapter.BuildOperationRequest(status, req.PackageId, operation, options, req.InstalledVersion ?? "");
        var response = await runner.RunAsync(procReq, cancel).ConfigureAwait(false);
        return adapter.ClassifyOperationResult(operation, response);
    }

    internal static string SerializeRequest(PackageManagerId manager, string packageId, PackageOperationKind operation, PackageOperationOptions options, string installedVersion = "", string installLocation = "", string targetVersion = "") =>
        JsonSerializer.Serialize(new Request
        {
            Manager = manager.ToString(),
            PackageId = packageId,
            Operation = operation.ToString(),
            Scope = options.Scope.ToString(),
            Version = options.Version ?? "",
            Architecture = options.Architecture.ToString(),
            Interactive = options.Interactive,
            SkipHashCheck = options.SkipHashCheck,
            IncludePrerelease = options.IncludePrerelease,
            Source = options.Source ?? "",
            Location = options.Location ?? "",
            MatchName = options.MatchName ?? "",
            InstalledVersion = installedVersion ?? "",
            InstallLocation = installLocation ?? "",
            TargetVersion = targetVersion ?? "",
        });
}
