using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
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

    // userWritableRootsForVerification: tests pass fixture folders here; null means the real user-profile folders.
    internal static async Task<PackageOperationResult> ExecuteAsync(string requestJson, string profileDir, CancellationToken cancel,
        IEnumerable<string> userWritableRootsForVerification = null, Action<string> onOutput = null)
    {
        var req = ParseAndValidate(requestJson, out var adapter, out var operation, out var options);

        // MAINT-57 & MAINT-59: Re-apply the fork and ignore hard gate in the worker from the profile's own files.
        // Issue 126: an unreadable fork list holds installs and updates here too.
        string gateVersion = !string.IsNullOrWhiteSpace(options.Version) ? options.Version : (req.TargetVersion ?? "").Trim();
        var gate = PackageGate.CheckStored(adapter.Id, req.PackageId, gateVersion, req.InstallLocation, operation, profileDir);
        if (!gate.Allowed)
            return new(gate.Outcome, -1, gate.Reason);

        // Issue 39: detection resolves managers through PATH, which includes user-writable folders. As administrator,
        // run only a manager whose program sits outside the user's folders and cannot be changed by non-administrators.
        // Audit issue 129: every launch goes through the guard, so detection's own version probe never runs such a program.
        var roots = userWritableRootsForVerification?.ToArray();
        var runner = new ElevatedGuard(PackageRunner.Current, roots);
        var status = await adapter.DetectAsync(runner, cancel).ConfigureAwait(false);
        string problem = status.State == PackageManagerState.Ready && !string.IsNullOrWhiteSpace(status.ExecutablePath)
            ? ElevatedExecutableProblem(status.ExecutablePath, roots) : runner.Refused ?? "";
        // WinGet on PATH is the per-user app alias; use the App Installer package's own program instead.
        if ((problem.Length > 0 || status.State != PackageManagerState.Ready) && adapter.Id == PackageManagerId.WinGet
            && WinGetAdapter.MachineWideExecutable(runner) is { Length: > 0 } packaged
            && ElevatedExecutableProblem(packaged, roots).Length == 0)
        {
            status = status with { State = PackageManagerState.Ready, ExecutablePath = packaged };
            problem = "";
        }
        if (problem.Length > 0)
            return new(PackageOperationOutcome.Failed, -1, $"Not run as administrator: {adapter.DisplayName} {problem}. Run it without administrator rights, or install it for all users.");
        if (status.State != PackageManagerState.Ready || string.IsNullOrWhiteSpace(status.ExecutablePath))
            throw new FileNotFoundException(adapter.DisplayName + " is not available on this computer.");

        var procReq = adapter.BuildOperationRequest(status, req.PackageId, operation, options, req.InstalledVersion ?? "");
        var response = await runner.RunAsync(procReq, cancel, onOutput).ConfigureAwait(false);
        return adapter.ClassifyOperationResult(operation, response);
    }

    /// Audit issue 129: refuses (without starting it) any program that is not safe to run as administrator.
    sealed class ElevatedGuard(IPackageProcessRunner inner, IEnumerable<string> roots) : IPackageProcessRunner
    {
        internal string Refused { get; private set; }
        public Task<PackageProcessResponse> RunAsync(PackageProcessRequest request, CancellationToken cancel, Action<string> onOutput = null)
        {
            string problem = ElevatedExecutableProblem(request.Executable, roots);
            if (problem.Length == 0) return inner.RunAsync(request, cancel, onOutput);
            Refused ??= problem;
            return Task.FromResult(new PackageProcessResponse(-1, "", "Not run as administrator: the program " + problem + "."));
        }
        public Task<string> HttpGetAsync(string url, string accept, CancellationToken cancel) => inner.HttpGetAsync(url, accept, cancel);
        public bool FileExists(string path) => inner.FileExists(path);
        public string FindOnPath(string fileName) => inner.FindOnPath(fileName);
    }

    // "" when the path is safe to run elevated, otherwise a short reason (path-free).
    internal static string ElevatedExecutableProblem(string path, IEnumerable<string> userWritableRoots = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return "was not found at a full path";
        string full = Path.GetFullPath(path);
        foreach (string root in userWritableRoots ?? DefaultUserWritableRoots())
            if (!string.IsNullOrWhiteSpace(root) && Path.IsPathFullyQualified(root) && MaintenanceApps.Inside(full, root))
                return "was found in your user folders, which programs without administrator rights can change";
        if (File.Exists(full) && (WritableByNonAdmins(new FileInfo(full).GetAccessControl()) || WritableByNonAdmins(new DirectoryInfo(Path.GetDirectoryName(full)).GetAccessControl())))
            return "was found in a folder that programs without administrator rights can change";
        return "";
    }

    static IEnumerable<string> DefaultUserWritableRoots() =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Path.GetTempPath(),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) is { Length: > 0 } pd ? Path.Combine(pd, "scoop") : "",
    ];

    static readonly SecurityIdentifier[] NonAdminSids =
    [
        new(WellKnownSidType.WorldSid, null),
        new(WellKnownSidType.AuthenticatedUserSid, null),
        new(WellKnownSidType.BuiltinUsersSid, null),
        new(WellKnownSidType.InteractiveSid, null),
    ];

    const FileSystemRights WriteRights = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete
        | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes;

    static bool WritableByNonAdmins(FileSystemSecurity acl)
    {
        string current = WindowsIdentity.GetCurrent().User?.Value;
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow || (rule.FileSystemRights & WriteRights) == 0) continue;
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (NonAdminSids.Contains(sid) || sid.Value == current) return true;
        }
        return false;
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
