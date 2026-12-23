// Adapted from UniGetUI (MIT, Copyright (c) 2025 Martí Climent), src/UniGetUI.PackageEngine.Managers.Chocolatey/Chocolatey.cs@8890daef, Helpers/ChocolateyPkgOperationHelper.cs@8890daef
using System.IO;
using System.Text;

namespace FileExplorer;

internal sealed class ChocolateyAdapter : IPackageManagerAdapter
{
    static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(120);
    static readonly HashSet<string> FalseIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "Directory", "Output is Id", "Did", "Features?", "Validation", "-", "being", "It", "Error", "Maximum", "This", "operable", "Invalid", "Chocolatey",
    };

    public PackageManagerId Id => PackageManagerId.Chocolatey;
    public string DisplayName => "Chocolatey";
    public string[] DefaultSources => ["community"];
    public PackageCapabilities Capabilities => new(
        SupportsScope: false,
        SupportsArch: true,
        SupportsInteractive: true,
        SupportsSkipHash: true,
        SupportsPrerelease: true,
        SupportsVersions: true,
        SupportsAdmin: true,
        SupportsCustomVersion: true,
        SupportedArches: [PackageArch.X86]
    );

    public bool ValidatePackageId(string packageId) =>
        !string.IsNullOrWhiteSpace(packageId)
        && packageId.Length <= 200
        && !packageId.StartsWith('-')
        && packageId.IndexOfAny(['"', '\'', '&', '|', ';', '<', '>', '`', '\r', '\n', '\t', '\\', '/', ' ']) < 0
        && !packageId.Contains("..", StringComparison.Ordinal);

    static string LocateExecutable(IPackageProcessRunner runner)
    {
        string def = Path.Combine(MaintenanceApps.ChocolateyRoot, "bin", "choco.exe");
        if (runner.FileExists(def)) return def;
        return runner.FindOnPath("choco.exe");
    }

    public async Task<PackageManagerStatus> DetectAsync(IPackageProcessRunner runner, CancellationToken cancel)
    {
        string exe = LocateExecutable(runner);
        if (string.IsNullOrEmpty(exe))
            return new(Id, DisplayName, PackageManagerState.NotFound, Sources: DefaultSources);

        var res = await runner.RunAsync(new(Id, "version", exe, ["--version"], OutputEncoding: Encoding.Default, Timeout: TimeSpan.FromSeconds(20)), cancel).ConfigureAwait(false);
        string ver = (res.Output ?? "").Trim().Split('\n')[0].Trim();
        if (res.ExitCode != 0 || ver.Length == 0)
            return new(Id, DisplayName, PackageManagerState.NotFound, Sources: DefaultSources, Error: res.Error.Trim());
        return new(Id, DisplayName, PackageManagerState.Ready, ver, exe, DefaultSources);
    }

    public async Task<PackageListResult> SearchAsync(IPackageProcessRunner runner, PackageManagerStatus status, string query, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(query)) return new(Id, []);
        var res = await runner.RunAsync(new(Id, "search", status.ExecutablePath, ["search", query.Trim(), "--limit-output"], OutputEncoding: Encoding.Default, Timeout: ListTimeout, PackageId: query.Trim()), cancel).ConfigureAwait(false);
        var entries = ParsePipeList(res.Output ?? "");
        bool ok = res.ExitCode is 0 or 2;
        return new(Id, entries, res.TimedOut || !ok, res.TimedOut ? "Chocolatey search timed out." : !ok ? $"Chocolatey search exited with {res.ExitCode}." : "");
    }

    // PC-28: Chocolatey 1.x requires --local-only for local packages; 2.x removed it and lists local packages by default.
    internal static int? ParseMajorVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return null;
        string token = version.Trim().Split(['.', '-', ' '], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return int.TryParse(token, out int major) && major >= 0 ? major : null;
    }

    internal static string[] InstalledArgs(string version) => ParseMajorVersion(version) switch
    {
        int major when major >= 2 => ["list", "--limit-output"],
        int major when major is 0 or 1 => ["list", "--local-only", "--limit-output"],
        _ => null,
    };

    public async Task<PackageListResult> ListInstalledAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel)
    {
        string[] args = InstalledArgs(status.Version);
        if (args == null)
            return new(Id, [], Incomplete: true, Warning: $"Unsupported Chocolatey version '{status.Version}'; cannot determine local-only listing arguments.");
        var res = await runner.RunAsync(new(Id, "installed", status.ExecutablePath, args, OutputEncoding: Encoding.Default, Timeout: ListTimeout), cancel).ConfigureAwait(false);
        var entries = ParseInstalled(res.Output ?? "");
        bool ok = res.ExitCode is 0 or 2;
        return new(Id, entries, res.TimedOut || !ok, res.TimedOut ? "Chocolatey list timed out." : !ok ? $"Chocolatey list exited with {res.ExitCode}." : "");
    }

    public async Task<PackageListResult> ListUpdatesAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel)
    {
        var res = await runner.RunAsync(new(Id, "updates", status.ExecutablePath, ["outdated"], OutputEncoding: Encoding.Default, Timeout: ListTimeout), cancel).ConfigureAwait(false);
        var (entries, malformed) = ParseOutdated(res.Output ?? "");
        bool ok = res.ExitCode is 0 or 2;
        bool incomplete = res.TimedOut || !ok || malformed;
        return new(Id, entries, incomplete, res.TimedOut ? "Chocolatey outdated timed out." : !ok ? $"Chocolatey outdated exited with {res.ExitCode}." : malformed ? "Chocolatey outdated contained unreadable rows." : "");
    }

    internal static PackageEntry[] ParsePipeList(string output)
    {
        List<PackageEntry> list = [];
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || !line.Contains('|')) continue;
            string[] parts = line.Split('|');
            if (parts.Length < 2) continue;
            string id = parts[0].Trim(), ver = parts[1].Trim();
            if (FalseIds.Contains(id) || ver.Length == 0) continue;
            list.Add(new(PackageManagerId.Chocolatey, id, id, ver, Source: "community", Scope: "This computer"));
        }
        return [.. list];
    }

    internal static PackageEntry[] ParseInstalled(string output)
    {
        var pipe = ParsePipeList(output);
        if (pipe.Length > 0) return pipe;
        List<PackageEntry> list = [];
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.Contains("packages installed", StringComparison.OrdinalIgnoreCase)) continue;
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || FalseIds.Contains(parts[0])) continue;
            list.Add(new(PackageManagerId.Chocolatey, parts[0], parts[0], parts[1], Source: "community", Scope: "This computer"));
        }
        return [.. list];
    }

    internal static (PackageEntry[] Entries, bool Malformed) ParseOutdated(string output)
    {
        List<PackageEntry> list = [];
        bool malformed = false;
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || !line.Contains('|')) continue;
            if (line.StartsWith("Output is ", StringComparison.OrdinalIgnoreCase)) continue;
            string[] parts = line.Split('|');
            if (parts.Length < 3) { malformed = true; continue; }
            string id = parts[0].Trim(), current = parts[1].Trim(), available = parts[2].Trim();
            bool pinned = parts.Length >= 4 && parts[3].Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
            if (FalseIds.Contains(id) || current.Length == 0 || available.Length == 0 || current == available) continue;
            // Native pinned packages are marked IsNativePinned so the gate treats them as not offered (MAINT-59).
            list.Add(new(PackageManagerId.Chocolatey, id, id, current, NewVersion: available, Source: "community", Scope: "This computer", IsNativePinned: pinned));
        }
        return ([.. list], malformed);
    }

    public async Task<PackageDetails> GetDetailsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel)
    {
        var res = await runner.RunAsync(new(Id, "details", status.ExecutablePath, ["info", entry.Id], OutputEncoding: Encoding.Default, Timeout: TimeSpan.FromSeconds(30), PackageId: entry.Id), cancel).ConfigureAwait(false);
        string text = res.Output ?? "";
        string desc = "", home = "", pub = "", lic = "", notes = "";
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string k = line[..colon].Trim().ToLowerInvariant(), v = line[(colon + 1)..].Trim();
            if (k is "summary" or "description" && desc.Length == 0) desc = v;
            else if (k is "software site" or "project url") home = v;
            else if (k is "author" or "owners") pub = v;
            else if (k is "software license" or "license") lic = v;
            else if (k is "release notes") notes = v;
        }
        return new(entry.Id, PackageManagerId.Chocolatey, entry.Source, entry.Name, desc, home, pub, pub, lic, entry.Version, entry.NewVersion, "Chocolatey package", "", "", notes);
    }

    public async Task<string[]> GetVersionsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel)
    {
        var res = await runner.RunAsync(new(Id, "versions", status.ExecutablePath, ["search", entry.Id, "--exact", "--all-versions"], OutputEncoding: Encoding.Default, Timeout: TimeSpan.FromSeconds(30), PackageId: entry.Id), cancel).ConfigureAwait(false);
        List<string> versions = [];
        foreach (string raw in (res.Output ?? "").Split('\n'))
        {
            string line = raw.Trim();
            if (!line.Contains("[Approved]", StringComparison.OrdinalIgnoreCase)) continue;
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Equals(entry.Id, StringComparison.OrdinalIgnoreCase))
                versions.Add(parts[1]);
        }
        return [.. versions];
    }

    public PackageProcessRequest BuildOperationRequest(PackageManagerStatus status, string packageId, PackageOperationKind operation, PackageOperationOptions options, string installedVersion = "")
    {
        if (!ValidatePackageId(packageId)) throw new ArgumentException("Invalid Chocolatey package ID: " + packageId);
        List<string> args =
        [
            operation switch
            {
                PackageOperationKind.Install => "install",
                PackageOperationKind.Update => "upgrade",
                PackageOperationKind.Uninstall => "uninstall",
                _ => throw new ArgumentOutOfRangeException(nameof(operation)),
            },
            packageId, "-y",
        ];
        if (options.Interactive) args.Add("--notsilent");
        if (operation != PackageOperationKind.Uninstall)
        {
            args.Add("--no-progress");
            if (options.Architecture == PackageArch.X86) args.Add("--forcex86");
            if (options.IncludePrerelease) args.Add("--prerelease");
            if (options.SkipHashCheck) { args.Add("--ignore-checksums"); args.Add("--force"); }
            if (!string.IsNullOrWhiteSpace(options.Version)) { args.Add("--version=" + options.Version.Trim()); args.Add("--allow-downgrade"); }
        }
        return new(Id, operation.ToString().ToLowerInvariant(), status.ExecutablePath, args, OutputEncoding: Encoding.Default, IsMutation: true, PackageId: packageId);
    }

    public PackageOperationResult ClassifyOperationResult(PackageOperationKind operation, PackageProcessResponse response)
    {
        string combined = ((response.Output ?? "") + "\n" + (response.Error ?? "")).Trim();
        if (response.ExitCode is 3010 or 1641)
            return new(PackageOperationOutcome.RestartRequired, response.ExitCode, "Restart required to finish.", combined);
        if (response.ExitCode == 1618)
            return new(PackageOperationOutcome.InstallerBusy, response.ExitCode, "Another installation is running.", combined);
        if (response.ExitCode is 0 or 1605 or 1614)
        {
            if (operation == PackageOperationKind.Update && combined.Contains("upgraded 0/", StringComparison.OrdinalIgnoreCase))
                return new(PackageOperationOutcome.Failed, response.ExitCode, "Chocolatey upgraded 0 packages.", combined);
            return new(PackageOperationOutcome.Succeeded, response.ExitCode, "Succeeded.", combined);
        }
        return new(PackageOperationOutcome.Failed, response.ExitCode, $"Chocolatey exited with code {response.ExitCode}.", combined, RetryInteractive: true, RetrySkipHash: true);
    }

    // MAINT-57: Chocolatey mutations always run through the administrator session.
    public bool NeedsElevation(PackageOperationKind operation, PackageOperationOptions options, PackageEntry entry = null) => true;
}
