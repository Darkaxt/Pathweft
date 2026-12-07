// Adapted from UniGetUI (MIT, Copyright (c) 2025 Martí Climent), src/UniGetUI.PackageEngine.Managers.PowerShell/PowerShell.cs@8890daef, PowerShell7/PowerShell7.cs@8890daef, Generic.NuGet/BaseNuGet.cs@8890daef
using System.IO;
using System.Text;
using System.Xml.Linq;

namespace FileExplorer;

internal static class PowerShellGalleryFeed
{
    const string GalleryV2 = "https://www.powershellgallery.com/api/v2";

    internal static async Task<PackageEntry[]> SearchAsync(IPackageProcessRunner runner, PackageManagerId manager, string query, CancellationToken cancel)
    {
        string escaped = query.Replace("'", "''");
        string url = $"{GalleryV2}/Packages()?$filter=substringof('{Uri.EscapeDataString(escaped)}',Id)%20and%20IsLatestVersion%20eq%20true&$orderby=DownloadCount%20desc&$skip=0&$top=50";
        string xml = await runner.HttpGetAsync(url, "application/atom+xml", cancel).ConfigureAwait(false);
        return ParseAtomEntries(xml, manager);
    }

    internal static async Task<string[]> GetVersionsAsync(IPackageProcessRunner runner, string id, CancellationToken cancel)
    {
        string url = $"{GalleryV2}/FindPackagesById()?id='{Uri.EscapeDataString(id)}'";
        string xml = await runner.HttpGetAsync(url, "application/atom+xml", cancel).ConfigureAwait(false);
        return ParseAtomVersions(xml);
    }

    internal static async Task<PackageDetails> GetDetailsAsync(IPackageProcessRunner runner, PackageEntry entry, CancellationToken cancel)
    {
        string ver = string.IsNullOrWhiteSpace(entry.NewVersion) ? entry.Version : entry.NewVersion;
        string url = $"{GalleryV2}/Packages(Id='{Uri.EscapeDataString(entry.Id)}',Version='{Uri.EscapeDataString(ver)}')";
        string xml = await runner.HttpGetAsync(url, "application/atom+xml", cancel).ConfigureAwait(false);
        return ParseAtomDetails(xml, entry);
    }

    internal static PackageEntry[] ParseAtomEntries(string xml, PackageManagerId manager)
    {
        List<PackageEntry> list = [];
        try
        {
            var doc = XDocument.Parse(xml);
            foreach (var entry in doc.Descendants().Where(e => e.Name.LocalName == "entry"))
            {
                var props = entry.Descendants().FirstOrDefault(e => e.Name.LocalName == "properties");
                string Val(string name) => props?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";
                string id = Val("Id");
                if (id.Length == 0) id = entry.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value.Trim() ?? "";
                string ver = Val("Version");
                string desc = Val("Description");
                if (id.Length > 0) list.Add(new(manager, id, id, ver, Source: "PSGallery", Description: desc));
            }
        }
        catch (System.Xml.XmlException) { }
        return [.. list];
    }

    internal static string[] ParseAtomVersions(string xml)
    {
        List<string> versions = [];
        try
        {
            var doc = XDocument.Parse(xml);
            foreach (var props in doc.Descendants().Where(e => e.Name.LocalName == "properties"))
            {
                string ver = props.Elements().FirstOrDefault(e => e.Name.LocalName == "Version")?.Value.Trim() ?? "";
                if (ver.Length > 0) versions.Add(ver);
            }
        }
        catch (System.Xml.XmlException) { }
        return versions.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(v => v, Comparer<string>.Create((a, b) => PackageVersionComparer.CompareKnown(a, b))).ToArray();
    }

    internal static PackageDetails ParseAtomDetails(string xml, PackageEntry entry)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            var props = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "properties");
            string Val(string name) => props?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";
            string contentUrl = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "content")?.Attribute("src")?.Value ?? "";
            string[] deps = Val("Dependencies").Split('|', StringSplitOptions.RemoveEmptyEntries).Select(d => d.Split(':')[0]).Where(d => d.Length > 0).ToArray();
            return new(entry.Id, entry.Manager, entry.Source, entry.Name, Val("Description"), Val("ProjectUrl"),
                Val("Authors"), Val("Authors"), Val("LicenseUrl"), entry.Version, Val("Version"),
                "PowerShell module", contentUrl, Val("PackageHash"), Val("ReleaseNotes"), deps);
        }
        catch (System.Xml.XmlException)
        {
            return new(entry.Id, entry.Manager, entry.Source, entry.Name, InstalledVersion: entry.Version, AvailableVersion: entry.NewVersion);
        }
    }
}

internal sealed class PowerShell5Adapter : IPackageManagerAdapter
{
    static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(120);
    const string InstalledScript =
        "$null = Get-Command Get-InstalledModule -ErrorAction Stop; $Error.Clear(); "
        + "Get-InstalledModule | ForEach-Object { $_.Name + [char]9 + $_.Version + [char]9 + $_.Repository }; "
        + "if (@($Error | Where-Object { -not ($_.Exception -is [Management.Automation.ArgumentTransformationMetadataException] -and $_.InvocationInfo.Line -match '^\\s*\\$(Installed|Updated)Date\\s*=\\s*\\$null\\s*$') }).Count -gt 0) { exit 1 }";

    public PackageManagerId Id => PackageManagerId.PowerShell5;
    public string DisplayName => "PowerShell 5";
    public string[] DefaultSources => ["PSGallery"];
    public PackageCapabilities Capabilities => new(
        SupportsScope: true,
        SupportsArch: false,
        SupportsInteractive: false,
        SupportsSkipHash: true,
        SupportsPrerelease: true,
        SupportsVersions: true,
        SupportsAdmin: true,
        SupportsCustomVersion: true
    );

    public bool ValidatePackageId(string packageId) =>
        !string.IsNullOrWhiteSpace(packageId)
        && packageId.Length <= 200
        && !packageId.StartsWith('-')
        && packageId.IndexOfAny(['"', '\'', '&', '|', ';', '<', '>', '`', '$', '(', ')', '{', '}', '\r', '\n', '\t', '\\', '/', ' ']) < 0
        && !packageId.Contains("..", StringComparison.Ordinal);

    static string LocateExecutable(IPackageProcessRunner runner)
    {
        string onPath = runner.FindOnPath("powershell.exe");
        if (!string.IsNullOrEmpty(onPath)) return onPath;
        string sys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        return runner.FileExists(sys) ? sys : null;
    }

    public async Task<PackageManagerStatus> DetectAsync(IPackageProcessRunner runner, CancellationToken cancel)
    {
        string exe = LocateExecutable(runner);
        if (string.IsNullOrEmpty(exe))
            return new(Id, DisplayName, PackageManagerState.NotFound, Sources: DefaultSources);
        var res = await runner.RunAsync(new(Id, "version", exe, ["-NoProfile", "-Command", "$PSVersionTable.PSVersion.ToString()"], OutputEncoding: Encoding.UTF8, Timeout: TimeSpan.FromSeconds(20)), cancel).ConfigureAwait(false);
        string ver = (res.Output ?? "").Trim().Split('\n')[0].Trim();
        if (res.ExitCode != 0 || ver.Length == 0)
            return new(Id, DisplayName, PackageManagerState.NotFound, Sources: DefaultSources, Error: res.Error.Trim());
        return new(Id, DisplayName, PackageManagerState.Ready, ver, exe, DefaultSources);
    }

    public async Task<PackageListResult> SearchAsync(IPackageProcessRunner runner, PackageManagerStatus status, string query, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(query)) return new(Id, []);
        try { return new(Id, await PowerShellGalleryFeed.SearchAsync(runner, Id, query.Trim(), cancel).ConfigureAwait(false)); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        { return new(Id, [], true, "PSGallery search failed: " + ex.Message); }
    }

    public async Task<PackageListResult> ListInstalledAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel)
    {
        var res = await runner.RunAsync(new(Id, "installed", status.ExecutablePath, ["-NoProfile", "-Command", InstalledScript], OutputEncoding: Encoding.UTF8, Timeout: ListTimeout), cancel).ConfigureAwait(false);
        var entries = ParseInstalledTsv(res.Output ?? "");
        bool incomplete = res.TimedOut || res.ExitCode != 0;
        return new(Id, entries, incomplete, incomplete ? (res.TimedOut ? "PowerShell 5 list timed out." : $"PowerShell 5 exited with {res.ExitCode}.") : "");
    }

    internal static PackageEntry[] ParseInstalledTsv(string output)
    {
        List<PackageEntry> list = [];
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (!line.Contains('\t')) continue;
            string[] parts = line.Split('\t');
            if (parts.Length < 2) continue;
            string name = parts[0].Trim(), ver = parts[1].Trim(), repo = parts.Length >= 3 ? parts[2].Trim() : "PSGallery";
            if (name.Length > 0) list.Add(new(PackageManagerId.PowerShell5, name, name, ver, Source: repo.Length > 0 ? repo : "PSGallery"));
        }
        return [.. list];
    }

    public async Task<PackageListResult> ListUpdatesAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel)
    {
        var installed = await ListInstalledAsync(runner, status, cancel).ConfigureAwait(false);
        List<PackageEntry> updates = [];
        bool incomplete = installed.Incomplete;
        string warn = installed.Warning;
        foreach (var entry in installed.Entries)
        {
            try
            {
                var versions = await PowerShellGalleryFeed.GetVersionsAsync(runner, entry.Id, cancel).ConfigureAwait(false);
                string latest = versions.FirstOrDefault(v => !v.Contains('-')) ?? "";
                if (latest.Length > 0 && PackageVersionComparer.CompareKnown(latest, entry.Version) > 0)
                    updates.Add(entry with { NewVersion = latest });
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
            {
                incomplete = true;
                if (warn.Length == 0) warn = $"PSGallery lookup failed for {entry.Id}: {ex.Message}";
            }
        }
        return new(Id, [.. updates], incomplete, warn);
    }

    public Task<PackageDetails> GetDetailsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel) =>
        PowerShellGalleryFeed.GetDetailsAsync(runner, entry, cancel);

    public Task<string[]> GetVersionsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel) =>
        PowerShellGalleryFeed.GetVersionsAsync(runner, entry.Id, cancel);

    public PackageProcessRequest BuildOperationRequest(PackageManagerStatus status, string packageId, PackageOperationKind operation, PackageOperationOptions options, string installedVersion = "")
    {
        if (!ValidatePackageId(packageId)) throw new ArgumentException("Invalid PowerShell 5 module ID: " + packageId);
        // Package ID is strictly validated (no quotes, $, ;, |, &, whitespace, etc.), and passed inside single-quoted PowerShell literal.
        var cmd = new StringBuilder("$ErrorActionPreference = 'Stop'; ");
        if (operation != PackageOperationKind.Uninstall)
            cmd.Append("[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12; ");

        if (operation == PackageOperationKind.Install)
        {
            cmd.Append($"Install-Module -Name '{packageId}' -Confirm:$false -Force");
            if (!string.IsNullOrWhiteSpace(options.Version)) cmd.Append($" -RequiredVersion '{options.Version.Trim()}'");
            if (options.Scope == PackageScope.User) cmd.Append(" -Scope CurrentUser");
            else if (options.Scope == PackageScope.Machine) cmd.Append(" -Scope AllUsers");
            if (options.IncludePrerelease) cmd.Append(" -AllowPrerelease");
            if (options.SkipHashCheck) cmd.Append(" -SkipPublisherCheck");
        }
        else if (operation == PackageOperationKind.Update)
        {
            cmd.Append($"Update-Module -Name '{packageId}' -Confirm:$false -Force");
            if (options.IncludePrerelease) cmd.Append(" -AllowPrerelease");
        }
        else
        {
            cmd.Append($"Uninstall-Module -Name '{packageId}' -Confirm:$false -Force");
        }
        cmd.Append("; exit 0");

        return new(Id, operation.ToString().ToLowerInvariant(), status.ExecutablePath, ["-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd.ToString()], OutputEncoding: Encoding.UTF8, IsMutation: true, PackageId: packageId);
    }

    public PackageOperationResult ClassifyOperationResult(PackageOperationKind operation, PackageProcessResponse response)
    {
        string combined = ((response.Output ?? "") + "\n" + (response.Error ?? "")).Trim();
        if (response.ExitCode == 0) return new(PackageOperationOutcome.Succeeded, 0, "Succeeded.", combined);
        bool admin = combined.Contains("AdminPrivilegesAreRequired", StringComparison.OrdinalIgnoreCase) || combined.Contains("AdminPrivilegeRequired", StringComparison.OrdinalIgnoreCase);
        return new(admin ? PackageOperationOutcome.NeedsAdmin : PackageOperationOutcome.Failed, response.ExitCode,
            admin ? "Administrator permission required." : $"PowerShell 5 exited with code {response.ExitCode}.", combined, RetryAsAdmin: true, RetrySkipHash: true);
    }

    public bool NeedsElevation(PackageOperationKind operation, PackageOperationOptions options, PackageEntry entry = null) =>
        options.RunAsAdministrator || options.Scope == PackageScope.Machine;
}

internal sealed class PowerShell7Adapter : IPackageManagerAdapter
{
    static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(120);
    const string InstalledScript =
        "$ErrorActionPreference = 'Stop'; $Error.Clear(); "
        + "foreach ($scope in 'AllUsers', 'CurrentUser') { "
        + "Write-Output ('##SCOPE:' + $scope + '##'); "
        + "try { Get-InstalledPSResource -Scope $scope | ForEach-Object { $_.Name + [char]9 + $_.Version + [char]9 + $_.Repository } } "
        + "catch { if ($_.FullyQualifiedErrorId -notlike 'InstalledPackageNotFound,*') { Write-Error $_ } } }; "
        + "if ($Error | Where-Object { $_.FullyQualifiedErrorId -notlike 'InstalledPackageNotFound,*' }) { exit 1 }; exit 0";

    public PackageManagerId Id => PackageManagerId.PowerShell7;
    public string DisplayName => "PowerShell 7";
    public string[] DefaultSources => ["PSGallery"];
    public PackageCapabilities Capabilities => new(
        SupportsScope: true,
        SupportsArch: false,
        SupportsInteractive: false,
        SupportsSkipHash: false,
        SupportsPrerelease: true,
        SupportsVersions: true,
        SupportsAdmin: true,
        SupportsCustomVersion: true
    );

    public bool ValidatePackageId(string packageId) =>
        !string.IsNullOrWhiteSpace(packageId)
        && packageId.Length <= 200
        && !packageId.StartsWith('-')
        && packageId.IndexOfAny(['"', '\'', '&', '|', ';', '<', '>', '`', '$', '(', ')', '{', '}', '\r', '\n', '\t', '\\', '/', ' ']) < 0
        && !packageId.Contains("..", StringComparison.Ordinal);

    static string LocateExecutable(IPackageProcessRunner runner)
    {
        string onPath = runner.FindOnPath("pwsh.exe");
        if (!string.IsNullOrEmpty(onPath)) return onPath;
        string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "pwsh.exe");
        return runner.FileExists(alias) ? alias : null;
    }

    public async Task<PackageManagerStatus> DetectAsync(IPackageProcessRunner runner, CancellationToken cancel)
    {
        string exe = LocateExecutable(runner);
        if (string.IsNullOrEmpty(exe))
            return new(Id, DisplayName, PackageManagerState.NotFound, Sources: DefaultSources);
        var res = await runner.RunAsync(new(Id, "version", exe, ["-NoProfile", "-Version"], OutputEncoding: Encoding.UTF8, Timeout: TimeSpan.FromSeconds(20)), cancel).ConfigureAwait(false);
        string ver = (res.Output ?? "").Trim().Split('\n')[0].Trim();
        if (res.ExitCode != 0 || ver.Length == 0)
            return new(Id, DisplayName, PackageManagerState.NotFound, Sources: DefaultSources, Error: res.Error.Trim());
        return new(Id, DisplayName, PackageManagerState.Ready, ver, exe, DefaultSources);
    }

    public async Task<PackageListResult> SearchAsync(IPackageProcessRunner runner, PackageManagerStatus status, string query, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(query)) return new(Id, []);
        try { return new(Id, await PowerShellGalleryFeed.SearchAsync(runner, Id, query.Trim(), cancel).ConfigureAwait(false)); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        { return new(Id, [], true, "PSGallery search failed: " + ex.Message); }
    }

    public async Task<PackageListResult> ListInstalledAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel)
    {
        var res = await runner.RunAsync(new(Id, "installed", status.ExecutablePath, ["-NoProfile", "-Command", InstalledScript], OutputEncoding: Encoding.UTF8, Timeout: ListTimeout), cancel).ConfigureAwait(false);
        var (entries, malformed) = ParseInstalledScopedTsv(res.Output ?? "");
        bool incomplete = res.TimedOut || res.ExitCode != 0 || malformed;
        return new(Id, entries, incomplete, incomplete ? (res.TimedOut ? "PowerShell 7 list timed out." : $"PowerShell 7 exited with {res.ExitCode}.") : "");
    }

    internal static (PackageEntry[] Entries, bool Malformed) ParseInstalledScopedTsv(string output)
    {
        List<PackageEntry> list = [];
        string scope = "AllUsers";
        bool malformed = false;
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith("##SCOPE:", StringComparison.Ordinal))
            {
                string[] s = line.Trim('#').Split(':');
                if (s.Length >= 2) scope = s[1];
                continue;
            }
            if (!line.Contains('\t')) continue;
            string[] parts = line.Split('\t');
            if (parts.Length < 3) { malformed = true; continue; }
            string name = parts[0].Trim(), ver = parts[1].Trim(), repo = parts[2].Trim();
            if (name.Length == 0) continue;
            bool isMachine = scope.Equals("AllUsers", StringComparison.OrdinalIgnoreCase);
            list.Add(new(PackageManagerId.PowerShell7, name, name, ver, Source: repo.Length > 0 ? repo : "PSGallery", Scope: isMachine ? "This computer" : "Current user", IsGlobal: isMachine));
        }
        return ([.. list], malformed);
    }

    public async Task<PackageListResult> ListUpdatesAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel)
    {
        var installed = await ListInstalledAsync(runner, status, cancel).ConfigureAwait(false);
        List<PackageEntry> updates = [];
        bool incomplete = installed.Incomplete;
        string warn = installed.Warning;
        foreach (var entry in installed.Entries)
        {
            try
            {
                var versions = await PowerShellGalleryFeed.GetVersionsAsync(runner, entry.Id, cancel).ConfigureAwait(false);
                string latest = versions.FirstOrDefault(v => !v.Contains('-')) ?? "";
                if (latest.Length > 0 && PackageVersionComparer.CompareKnown(latest, entry.Version) > 0)
                    updates.Add(entry with { NewVersion = latest });
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
            {
                incomplete = true;
                if (warn.Length == 0) warn = $"PSGallery lookup failed for {entry.Id}: {ex.Message}";
            }
        }
        return new(Id, [.. updates], incomplete, warn);
    }

    public Task<PackageDetails> GetDetailsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel) =>
        PowerShellGalleryFeed.GetDetailsAsync(runner, entry, cancel);

    public Task<string[]> GetVersionsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel) =>
        PowerShellGalleryFeed.GetVersionsAsync(runner, entry.Id, cancel);

    public PackageProcessRequest BuildOperationRequest(PackageManagerStatus status, string packageId, PackageOperationKind operation, PackageOperationOptions options, string installedVersion = "")
    {
        if (!ValidatePackageId(packageId)) throw new ArgumentException("Invalid PowerShell 7 resource ID: " + packageId);
        string scope = options.Scope == PackageScope.Machine ? "AllUsers" : "CurrentUser";
        var cmd = new StringBuilder("$ErrorActionPreference = 'Stop'; ");
        if (operation == PackageOperationKind.Install)
        {
            cmd.Append($"Install-PSResource -Name '{packageId}' -Confirm:$false -Scope {scope} -TrustRepository -AcceptLicense");
            if (!string.IsNullOrWhiteSpace(options.Version)) cmd.Append($" -Version '{options.Version.Trim()}'");
            if (options.IncludePrerelease) cmd.Append(" -Prerelease");
        }
        else if (operation == PackageOperationKind.Update)
        {
            cmd.Append($"Update-PSResource -Name '{packageId}' -Confirm:$false -Force -Scope {scope} -TrustRepository -AcceptLicense");
            if (options.IncludePrerelease) cmd.Append(" -Prerelease");
        }
        else
        {
            cmd.Append($"Uninstall-PSResource -Name '{packageId}' -Confirm:$false -Scope {scope}");
            if (!PackageVersionComparer.IsUnknown(installedVersion)) cmd.Append($" -Version '{installedVersion.Trim()}'");
        }
        cmd.Append("; exit 0");
        return new(Id, operation.ToString().ToLowerInvariant(), status.ExecutablePath, ["-NoProfile", "-Command", cmd.ToString()], OutputEncoding: Encoding.UTF8, IsMutation: true, PackageId: packageId);
    }

    public PackageOperationResult ClassifyOperationResult(PackageOperationKind operation, PackageProcessResponse response)
    {
        string combined = ((response.Output ?? "") + "\n" + (response.Error ?? "")).Trim();
        if (response.ExitCode == 0) return new(PackageOperationOutcome.Succeeded, 0, "Succeeded.", combined);
        bool admin = combined.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) || combined.Contains("UnauthorizedAccess", StringComparison.OrdinalIgnoreCase);
        return new(admin ? PackageOperationOutcome.NeedsAdmin : PackageOperationOutcome.Failed, response.ExitCode,
            admin ? "Administrator permission required." : $"PowerShell 7 exited with code {response.ExitCode}.", combined, RetryAsAdmin: true);
    }

    public bool NeedsElevation(PackageOperationKind operation, PackageOperationOptions options, PackageEntry entry = null) =>
        options.RunAsAdministrator || options.Scope == PackageScope.Machine || entry?.IsGlobal == true;
}
