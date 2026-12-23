// Adapted from UniGetUI (MIT, Copyright (c) 2025 Martí Climent), src/UniGetUI.PackageEngine.Managers.WinGet/ClientHelpers/SystemWinGetLocator.cs@8890daef, WinGetCliHelper.cs@8890daef, Helpers/WinGetPkgOperationHelper.cs@8890daef
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FileExplorer;

internal sealed partial class WinGetAdapter : IPackageManagerAdapter
{
    static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(120);
    const string AppxRepositoryKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
    const uint NoApplicationsFound = 0x8A150014;

    public PackageManagerId Id => PackageManagerId.WinGet;
    public string DisplayName => "WinGet";
    public string[] DefaultSources => ["winget", "msstore"];
    public PackageCapabilities Capabilities => new(
        SupportsScope: true,
        SupportsArch: true,
        SupportsInteractive: true,
        SupportsSkipHash: true,
        SupportsPrerelease: false,
        SupportsVersions: true,
        SupportsAdmin: true,
        SupportsCustomVersion: true,
        SupportedArches: [PackageArch.X64, PackageArch.X86, PackageArch.Arm64]
    );

    public bool ValidatePackageId(string packageId) =>
        !string.IsNullOrWhiteSpace(packageId)
        && packageId.Length <= 200
        && !packageId.StartsWith('-')
        && !packageId.EndsWith('…')
        && packageId.IndexOfAny(['"', '\'', '&', '|', ';', '<', '>', '`', '\r', '\n', '\t', '\\', '/']) < 0
        && !packageId.Contains("..", StringComparison.Ordinal);

    public async Task<PackageManagerStatus> DetectAsync(IPackageProcessRunner runner, CancellationToken cancel)
    {
        string exe = LocateExecutable(runner);
        if (string.IsNullOrEmpty(exe))
            return new(Id, DisplayName, PackageManagerState.NotFound, Sources: DefaultSources);

        var res = await runner.RunAsync(new(Id, "version", exe, ["--version"], OutputEncoding: Encoding.UTF8, Timeout: TimeSpan.FromSeconds(20)), cancel).ConfigureAwait(false);
        string ver = (res.Output ?? "").Trim();
        if (res.ExitCode != 0 || ver.Length == 0)
            return new(Id, DisplayName, PackageManagerState.NotFound, Sources: DefaultSources, Error: res.Error.Trim());
        return new(Id, DisplayName, PackageManagerState.Ready, ver.Split('\n')[0].Trim(), exe, DefaultSources);
    }

    static string LocateExecutable(IPackageProcessRunner runner)
    {
        string onPath = runner.FindOnPath("winget.exe");
        if (!string.IsNullOrEmpty(onPath)) return onPath;

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var installDirs = ReadAppInstallerInstallDirectories();
        if (installDirs.Count == 0) return null;

        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            string alias = Path.Join(localAppData, "Microsoft", "WindowsApps", "winget.exe");
            if (runner.FileExists(alias)) return alias;
        }
        foreach (string dir in installDirs)
        {
            string candidate = Path.Join(dir, "winget.exe");
            if (runner.FileExists(candidate)) return candidate;
        }
        return null;
    }

    // Issue 39: the App Installer package's own winget.exe (under Program Files\WindowsApps), not the per-user alias,
    // for the elevated worker. Null when it is not installed or not visible to this runner.
    internal static string MachineWideExecutable(IPackageProcessRunner runner)
    {
        foreach (string dir in ReadAppInstallerInstallDirectories())
        {
            string candidate = Path.Join(dir, "winget.exe");
            if (runner.FileExists(candidate)) return candidate;
        }
        return null;
    }

    static IReadOnlyList<string> ReadAppInstallerInstallDirectories()
    {
        List<(Version Version, string Directory)> matches = [];
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(AppxRepositoryKey);
            if (root == null) return [];
            foreach (string fullName in root.GetSubKeyNames())
            {
                string[] pieces = fullName.Split('_');
                if (pieces.Length < 4 || !pieces[0].Equals("Microsoft.DesktopAppInstaller", StringComparison.OrdinalIgnoreCase)
                    || !pieces[^1].Equals("8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase)) continue;
                using var entry = root.OpenSubKey(fullName);
                if (entry?.GetValue("PackageRootFolder") is not string dir || string.IsNullOrWhiteSpace(dir)) continue;
                var ver = Version.TryParse(pieces[1], out var v) ? v : new Version(0, 0);
                matches.Add((ver, dir));
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return matches.OrderByDescending(m => m.Version).Select(m => m.Directory).ToArray();
    }

    static bool IsListingFailure(int exitCode) => exitCode != 0 && unchecked((uint)exitCode) != NoApplicationsFound;

    static string DetectSourceFailure(IEnumerable<string> lines, string stderr)
    {
        foreach (string raw in lines.Concat((stderr ?? "").Split('\n')))
        {
            string s = raw.TrimStart();
            if (s.StartsWith("Failed when searching source", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("Failed when opening source", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("Failed in attempting to update the source", StringComparison.OrdinalIgnoreCase))
                return s.Trim();
        }
        return null;
    }

    public async Task<PackageListResult> SearchAsync(IPackageProcessRunner runner, PackageManagerStatus status, string query, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(query)) return new(Id, []);
        var args = new List<string> { "search", query.Trim(), "--count", "100", "--accept-source-agreements" };
        var res = await runner.RunAsync(new(Id, "search", status.ExecutablePath, args, OutputEncoding: Encoding.UTF8, Timeout: ListTimeout, PackageId: query.Trim()), cancel).ConfigureAwait(false);
        var lines = (res.Output ?? "").Split('\n');
        var entries = ParseSearch(lines);
        string srcFail = DetectSourceFailure(lines, res.Error);
        bool incomplete = res.TimedOut || IsListingFailure(res.ExitCode) || srcFail != null;
        string warn = res.TimedOut ? "WinGet search timed out." : srcFail ?? (IsListingFailure(res.ExitCode) ? $"WinGet exited with 0x{res.ExitCode:X8}: {res.Error.Trim()}" : "");
        return new(Id, entries, incomplete, warn);
    }

    public async Task<PackageListResult> ListInstalledAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel)
    {
        var res = await runner.RunAsync(new(Id, "installed", status.ExecutablePath, ["list", "--accept-source-agreements"], OutputEncoding: Encoding.UTF8, Timeout: ListTimeout), cancel).ConfigureAwait(false);
        var lines = (res.Output ?? "").Split('\n');
        var entries = ParseInstalled(lines);
        string srcFail = DetectSourceFailure(lines, res.Error);
        bool incomplete = res.TimedOut || IsListingFailure(res.ExitCode) || srcFail != null;
        string warn = res.TimedOut ? "WinGet list timed out." : srcFail ?? (IsListingFailure(res.ExitCode) ? $"WinGet exited with 0x{res.ExitCode:X8}: {res.Error.Trim()}" : "");
        return new(Id, entries, incomplete, warn);
    }

    public async Task<PackageListResult> ListUpdatesAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel)
    {
        var res = await runner.RunAsync(new(Id, "updates", status.ExecutablePath, ["update", "--include-unknown", "--accept-source-agreements"], OutputEncoding: Encoding.UTF8, Timeout: ListTimeout), cancel).ConfigureAwait(false);
        var lines = (res.Output ?? "").Split('\n');
        var entries = WithoutUnknown(ParseUpdates(lines), Settings.PackagesUnknownUpdates);
        string srcFail = DetectSourceFailure(lines, res.Error);
        bool incomplete = res.TimedOut || IsListingFailure(res.ExitCode) || srcFail != null;
        string warn = res.TimedOut ? "WinGet updates timed out." : srcFail ?? (IsListingFailure(res.ExitCode) ? $"WinGet exited with 0x{res.ExitCode:X8}: {res.Error.Trim()}" : "");
        return new(Id, entries, incomplete, warn);
    }

    internal static PackageEntry[] ParseSearch(IEnumerable<string> lines)
    {
        List<PackageEntry> list = [];
        foreach (var table in WinGetTableLayout.ReadTables(lines))
        {
            var layout = table.Layout;
            foreach (string row in table.Rows)
            {
                string name = layout.GetCell(row, WinGetTableLayout.NameColumn);
                string id = layout.GetCell(row, WinGetTableLayout.IdColumn);
                string version = layout.GetCell(row, WinGetTableLayout.VersionColumn);
                string source = layout.HasSourceColumn ? layout.GetCell(row, layout.LastColumn) : "winget";
                if (id.Length == 0) continue;
                list.Add(new(PackageManagerId.WinGet, id, name.Length > 0 ? name : id, version, Source: source.Length > 0 ? source : "winget", IsTruncatedId: id.EndsWith('…')));
            }
        }
        return [.. list];
    }

    internal static PackageEntry[] ParseInstalled(IEnumerable<string> lines)
    {
        List<PackageEntry> list = [];
        foreach (var table in WinGetTableLayout.ReadTables(lines))
        {
            var layout = table.Layout;
            foreach (string row in table.Rows)
            {
                string name = layout.GetCell(row, WinGetTableLayout.NameColumn);
                string id = layout.GetCell(row, WinGetTableLayout.IdColumn);
                string version = layout.GetCell(row, WinGetTableLayout.VersionColumn);
                string source = layout.HasSourceColumn ? layout.GetCell(row, layout.LastColumn) : "";
                if (id.Length == 0) continue;
                list.Add(new(PackageManagerId.WinGet, id, name.Length > 0 ? name : id, version, Source: source, IsTruncatedId: id.EndsWith('…')));
            }
        }
        return [.. list];
    }

    // MAINT-82: an app whose installed version WinGet cannot read is offered as an update every time, and updating it
    // reinstalls it; it is listed only when the owner turns on "Include apps whose installed version is unknown".
    internal static PackageEntry[] WithoutUnknown(PackageEntry[] entries, bool include) =>
        include ? entries : entries.Where(e => !PackageVersionComparer.IsUnknown(e.Version)).ToArray();

    // PC-29: in microsoft/winget-cli (src/AppInstallerCLICore/Workflows/ShowFlow.cpp ReportListResult and
    // UpdateFlow.cpp SelectLatestApplicableUpdate), normal upgrades are printed in the first table followed
    // by the localized UpgradesAvailable count line ("{0} upgrades available.", with ASCII digits in every
    // locale). Explicit-only/pinned upgrades are printed in a separate table with no count line after it
    // and a notice line before its header; the count of pinned packages may follow it. Proof: table 0 is eligible
    // iff no text line stands before its header (other than a source's failure) and the next non-empty line after it,
    // where that has a number, holds its row count. Everything else is held.
    internal static PackageEntry[] ParseUpdates(IEnumerable<string> lines)
    {
        List<PackageEntry> list = [];
        int tableIndex = 0;
        foreach (var table in WinGetTableLayout.ReadTables(lines))
        {
            var layout = table.Layout;
            if (layout.ColumnCount < 4) { tableIndex++; continue; }
            var numbers = ExtractNumbers(table.FollowingLine);
            bool eligible = tableIndex == 0
                && (!(table.PrecedingLine ?? "").Any(char.IsLetterOrDigit) || DetectSourceFailure([table.PrecedingLine], null) != null)
                && (numbers.Count == 0 || numbers.Contains(table.Rows.Count) || (table.SkippedRows > 0 && numbers.Contains(table.Rows.Count + table.SkippedRows)));
            string heldReason = eligible
                ? ""
                : tableIndex == 0 ? "WinGet did not list this as an ordinary upgrade (held from automatic updates)"
                : "WinGet requires explicit targeting for this upgrade (held from automatic updates)";
            tableIndex++;
            foreach (string row in table.Rows)
            {
                if (!layout.IsRowReaching(row, WinGetTableLayout.AvailableColumn)) continue;
                string name = layout.GetCell(row, WinGetTableLayout.NameColumn);
                string id = layout.GetCell(row, WinGetTableLayout.IdColumn);
                string version = layout.GetCell(row, WinGetTableLayout.VersionColumn);
                string newVersion = layout.HasSourceColumn
                    ? layout.GetCell(row, WinGetTableLayout.AvailableColumn, layout.LastColumn)
                    : layout.GetCell(row, WinGetTableLayout.AvailableColumn, layout.ColumnCount);
                string source = layout.HasSourceColumn ? layout.GetCell(row, layout.LastColumn) : "winget";
                if (id.Length == 0 || newVersion.Length == 0) continue;
                list.Add(new(PackageManagerId.WinGet, id, name.Length > 0 ? name : id, version, NewVersion: newVersion, Source: source.Length > 0 ? source : "winget", IsTruncatedId: id.EndsWith('…'), ExplicitOnlyReason: heldReason));
            }
        }
        return [.. list];
    }

    static List<int> ExtractNumbers(string text)
    {
        var result = new List<int>();
        if (string.IsNullOrEmpty(text)) return result;
        int i = 0;
        while (i < text.Length)
        {
            if (text[i] is >= '0' and <= '9')
            {
                int start = i;
                while (i < text.Length && text[i] is >= '0' and <= '9') i++;
                if (int.TryParse(text[start..i], out int n)) result.Add(n);
            }
            else i++;
        }
        return result;
    }

    public async Task<PackageDetails> GetDetailsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel)
    {
        var args = new List<string> { "show", "--id", entry.Id, "--exact", "--accept-source-agreements" };
        if (!string.IsNullOrWhiteSpace(entry.Source) && entry.Source != "WinGet") { args.Add("--source"); args.Add(entry.Source); }
        var res = await runner.RunAsync(new(Id, "details", status.ExecutablePath, args, OutputEncoding: Encoding.UTF8, Timeout: TimeSpan.FromSeconds(30), PackageId: entry.Id), cancel).ConfigureAwait(false);
        return ParseShowOutput(entry, res.Output ?? "");
    }

    internal static PackageDetails ParseShowOutput(PackageEntry entry, string text)
    {
        string desc = "", home = "", pub = entry.Publisher, author = "", lic = "", instType = "", instUrl = "", instHash = "", notes = "";
        List<string> deps = [];
        bool inDeps = false;
        foreach (string raw in text.Split('\n'))
        {
            string line = WinGetTableLayout.CleanLine(raw);
            if (string.IsNullOrWhiteSpace(line)) { inDeps = false; continue; }
            if (inDeps && char.IsWhiteSpace(raw[0])) { deps.Add(line.Trim()); continue; }
            inDeps = false;
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string key = line[..colon].Trim();
            string val = line[(colon + 1)..].Trim();
            switch (key.ToLowerInvariant())
            {
                case "description": desc = val; break;
                case "homepage": case "publisher url": if (home.Length == 0) home = val; break;
                case "publisher": pub = val; break;
                case "author": author = val; break;
                case "license": case "licence": lic = val; break;
                case "installer type": instType = val; break;
                case "installer url": instUrl = val; break;
                case "installer sha256": instHash = val; break;
                case "release notes url": notes = val; break;
                case "dependencies": case "package dependencies": inDeps = true; if (val.Length > 0) deps.Add(val); break;
            }
        }
        return new(entry.Id, PackageManagerId.WinGet, entry.Source, entry.Name, desc, home, pub, author, lic, entry.Version, entry.NewVersion, instType, instUrl, instHash, notes, [.. deps]);
    }

    public async Task<string[]> GetVersionsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel)
    {
        var res = await runner.RunAsync(new(Id, "versions", status.ExecutablePath, ["show", "--id", entry.Id, "--exact", "--versions", "--accept-source-agreements"], OutputEncoding: Encoding.UTF8, Timeout: TimeSpan.FromSeconds(30), PackageId: entry.Id), cancel).ConfigureAwait(false);
        return ParseVersions(res.Output ?? "");
    }

    internal static string[] ParseVersions(string text)
    {
        List<string> versions = [];
        bool afterSep = false;
        foreach (string raw in text.Split('\n'))
        {
            string line = WinGetTableLayout.CleanLine(raw).Trim();
            if (!afterSep) { if (WinGetTableLayout.IsSeparatorLine(line)) afterSep = true; continue; }
            if (line.Length > 0 && !line.Contains(' ')) versions.Add(line);
        }
        return [.. versions];
    }

    public PackageProcessRequest BuildOperationRequest(PackageManagerStatus status, string packageId, PackageOperationKind operation, PackageOperationOptions options, string installedVersion = "")
    {
        if (!ValidatePackageId(packageId)) throw new ArgumentException("Invalid WinGet package ID: " + packageId);
        List<string> args =
        [
            operation switch
            {
                PackageOperationKind.Install => "install",
                PackageOperationKind.Update => "update",
                PackageOperationKind.Uninstall => "uninstall",
                _ => throw new ArgumentOutOfRangeException(nameof(operation)),
            },
            "--accept-source-agreements", "--disable-interactivity",
        ];
        // MAINT-77: by exact name when WinGet could not find the installed app by its ID.
        if (operation != PackageOperationKind.Install && !string.IsNullOrWhiteSpace(options.MatchName)) args.InsertRange(1, ["--name", options.MatchName.Trim(), "--exact"]);
        else args.InsertRange(1, ["--id", packageId, "--exact"]);
        if (!string.IsNullOrWhiteSpace(options.Source) && !options.Source.Equals("WinGet", StringComparison.OrdinalIgnoreCase))
        { args.Add("--source"); args.Add(options.Source); }
        if (options.Scope == PackageScope.User) { args.Add("--scope"); args.Add("user"); }
        else if (options.Scope == PackageScope.Machine) { args.Add("--scope"); args.Add("machine"); }

        if (operation == PackageOperationKind.Uninstall)
        {
            if (!PackageVersionComparer.IsUnknown(installedVersion)) { args.Add("--version"); args.Add(installedVersion); }
        }
        else if (!string.IsNullOrWhiteSpace(options.Version))
        {
            args.Add("--version"); args.Add(options.Version.Trim());
        }

        args.Add(options.Interactive ? "--interactive" : "--silent");
        if (operation == PackageOperationKind.Update) args.Add("--include-unknown");
        if (operation != PackageOperationKind.Uninstall)
        {
            args.Add("--accept-package-agreements");
            if (options.SkipHashCheck) args.Add("--ignore-security-hash");
            string arch = options.Architecture switch { PackageArch.X86 => "x86", PackageArch.X64 => "x64", PackageArch.Arm64 => "arm64", _ => "" };
            if (arch.Length > 0) { args.Add("--architecture"); args.Add(arch); }
            if (!string.IsNullOrWhiteSpace(options.Location)) { args.Add("--location"); args.Add(options.Location.Trim()); }
        }

        return new(Id, operation.ToString().ToLowerInvariant(), status.ExecutablePath, args, OutputEncoding: Encoding.UTF8, IsMutation: true, PackageId: packageId);
    }

    public PackageOperationResult ClassifyOperationResult(PackageOperationKind operation, PackageProcessResponse response)
    {
        uint code = unchecked((uint)response.ExitCode);
        string combined = ((response.Output ?? "") + "\n" + (response.Error ?? "")).Trim();
        if (code is 0 or 0x8A15010D or 0x8A15010E or 0x8A15004F)
            return new(PackageOperationOutcome.Succeeded, response.ExitCode, "Succeeded.", combined);
        if (code is 0x8A150109 or 0x8A15010B or 3010 or 1641)
            return new(PackageOperationOutcome.RestartRequired, response.ExitCode, "Restart required to finish.", combined);
        if (code is 0x8A150077 or 0x8A15010C or 0x8A150005 or 1602 or 1223)
            return new(PackageOperationOutcome.Cancelled, response.ExitCode, "Operation cancelled.", combined);
        if (code is 0x8A150102 or 1618)
            return new(PackageOperationOutcome.InstallerBusy, response.ExitCode, "Another installation is running.", combined);
        if (code == 0x8A150011)
            return new(PackageOperationOutcome.Failed, response.ExitCode, "Installer hash mismatch.", combined, RetrySkipHash: true);
        // MAINT-71: the newer version uses another installer technology; WinGet asks for uninstall then install.
        if (code == 0x8A15008E || combined.Contains("install technology is different", StringComparison.OrdinalIgnoreCase))
            return new(PackageOperationOutcome.Failed, response.ExitCode, "The new version uses a different installer. Uninstall it, then install the new version.", combined, Resolution: PackageResolution.Reinstall);
        // MAINT-71: the package needs an install folder (--location).
        if (code == 0x8A15005F || combined.Contains("Install location is required", StringComparison.OrdinalIgnoreCase))
            return new(PackageOperationOutcome.Failed, response.ExitCode, "This package needs an install folder. Choose one, then install.", combined, Resolution: PackageResolution.ChooseLocation);
        // MAINT-71, MAINT-75: the app or one of its files is in use (a running portable app cannot be replaced, a running Store app blocks its update).
        if (code is 0x8A150101 or 0x8A150103 or 0x8A150111 or 0x8A150052 or 0x80073D02 || combined.Contains("need to be closed", StringComparison.OrdinalIgnoreCase))
            return new(PackageOperationOutcome.Failed, response.ExitCode, "The app or one of its files is in use. Close the app, then retry.", combined, Resolution: PackageResolution.AppInUse);
        // MAINT-77: WinGet could not find the installed app by its ID (it still lists it by name).
        if (code == 0x8A150014 && operation != PackageOperationKind.Install)
            return new(PackageOperationOutcome.Failed, response.ExitCode, "WinGet could not find the installed app by its ID.", combined, RetryAsAdmin: true, RetryInteractive: true, Resolution: PackageResolution.MatchByName);
        if (code is 0x8A150019 or 0x80073D28)
            return new(PackageOperationOutcome.NeedsAdmin, response.ExitCode, "Administrator permission required.", combined, RetryAsAdmin: true);
        return new(PackageOperationOutcome.Failed, response.ExitCode, $"WinGet exited with code 0x{code:X8}.", combined, RetryAsAdmin: true, RetryInteractive: true);
    }

    // MAINT-70: WinGet changes go through Pathweft's administrator session unless the package is known to be
    // installed for the current user only, so installers never raise their own UAC prompts.
    public bool NeedsElevation(PackageOperationKind operation, PackageOperationOptions options, PackageEntry entry = null) =>
        options.RunAsAdministrator || options.Scope == PackageScope.Machine || options.Scope != PackageScope.User && !UserOnly(entry);

    internal static bool UserOnly(PackageEntry entry)
    {
        if (entry == null) return false;
        if (entry.Scope.Equals("User", StringComparison.OrdinalIgnoreCase) || entry.DesktopApp?.Scope == "Current user") return true;
        string location = entry.InstallLocation.Length > 0 ? entry.InstallLocation : entry.DesktopApp?.Location ?? "";
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return location.Length > 0 && profile.Length > 0 && MaintenanceApps.Inside(location, profile);
    }
}
