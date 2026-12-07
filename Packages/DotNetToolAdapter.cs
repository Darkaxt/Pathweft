// Adapted from UniGetUI (MIT, Copyright (c) 2025 Martí Climent), src/UniGetUI.PackageEngine.Managers.Dotnet/DotNet.cs@8890daef, Helpers/DotNetPkgOperationHelper.cs@8890daef, Generic.NuGet/Internal/NuGetV3Client.cs@8890daef
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

internal sealed class DotNetToolAdapter : IPackageManagerAdapter
{
    static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(120);
    const string NuGetSearchUrl = "https://azuresearch-usnc.nuget.org/query";
    const string NuGetFlatUrl = "https://api.nuget.org/v3-flatcontainer";

    public PackageManagerId Id => PackageManagerId.DotNetTool;
    public string DisplayName => ".NET Tool";
    public string[] DefaultSources => ["nuget.org"];
    public PackageCapabilities Capabilities => new(
        SupportsScope: false,
        SupportsArch: true,
        SupportsInteractive: false,
        SupportsSkipHash: false,
        SupportsPrerelease: true,
        SupportsVersions: true,
        SupportsAdmin: true,
        SupportsCustomVersion: true,
        SupportedArches: [PackageArch.X64, PackageArch.X86, PackageArch.Arm64]
    );

    public bool ValidatePackageId(string packageId) =>
        !string.IsNullOrWhiteSpace(packageId)
        && packageId.Length <= 200
        && !packageId.StartsWith('-')
        && packageId.IndexOfAny(['"', '\'', '&', '|', ';', '<', '>', '`', '\r', '\n', '\t', '\\', '/', ' ']) < 0
        && !packageId.Contains("..", StringComparison.Ordinal);

    public async Task<PackageManagerStatus> DetectAsync(IPackageProcessRunner runner, CancellationToken cancel)
    {
        string exe = runner.FindOnPath("dotnet.exe");
        if (string.IsNullOrEmpty(exe))
            return new(Id, DisplayName, PackageManagerState.NotFound, Sources: DefaultSources);
        var res = await runner.RunAsync(new(Id, "version", exe, ["--version"], OutputEncoding: Encoding.UTF8, Timeout: TimeSpan.FromSeconds(20)), cancel).ConfigureAwait(false);
        string ver = (res.Output ?? "").Trim().Split('\n')[0].Trim();
        if (res.ExitCode != 0 || ver.Length == 0)
            return new(Id, DisplayName, PackageManagerState.NotFound, Sources: DefaultSources, Error: res.Error.Trim());
        return new(Id, DisplayName, PackageManagerState.Ready, ver, exe, DefaultSources);
    }

    public async Task<PackageListResult> SearchAsync(IPackageProcessRunner runner, PackageManagerStatus status, string query, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(query)) return new(Id, []);
        try
        {
            string url = $"{NuGetSearchUrl}?q={Uri.EscapeDataString(query.Trim())}&packageType=DotnetTool&take=50&semVerLevel=2.0.0";
            string json = await runner.HttpGetAsync(url, "application/json", cancel).ConfigureAwait(false);
            return new(Id, ParseNuGetSearch(json));
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or JsonException or TaskCanceledException)
        {
            return new(Id, [], true, "NuGet search failed: " + ex.Message);
        }
    }

    internal static PackageEntry[] ParseNuGetSearch(string json)
    {
        List<PackageEntry> list = [];
        try
        {
            if (JsonNode.Parse(json) is JsonObject root && root["data"] is JsonArray data)
            {
                foreach (var item in data.OfType<JsonObject>())
                {
                    string id = item["id"]?.ToString() ?? "";
                    string ver = item["version"]?.ToString() ?? "";
                    string desc = item["description"]?.ToString() ?? "";
                    if (id.Length > 0) list.Add(new(PackageManagerId.DotNetTool, id, id, ver, Source: "nuget.org", Description: desc));
                }
            }
        }
        catch (JsonException) { }
        return [.. list];
    }

    public async Task<PackageListResult> ListInstalledAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel)
    {
        var res = await runner.RunAsync(new(Id, "installed", status.ExecutablePath, ["tool", "list", "--global"], OutputEncoding: Encoding.UTF8, Timeout: ListTimeout), cancel).ConfigureAwait(false);
        var entries = ParseInstalled(res.Output ?? "");
        bool incomplete = res.TimedOut || res.ExitCode != 0;
        return new(Id, entries, incomplete, incomplete ? (res.TimedOut ? ".NET Tool list timed out." : $"dotnet tool list exited with {res.ExitCode}.") : "");
    }

    internal static PackageEntry[] ParseInstalled(string output)
    {
        List<PackageEntry> list = [];
        bool afterSep = false;
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (!afterSep) { if (line.StartsWith("---", StringComparison.Ordinal)) afterSep = true; continue; }
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            list.Add(new(PackageManagerId.DotNetTool, parts[0], parts[0], parts[1], Source: "nuget.org", Scope: "Current user", IsGlobal: true));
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
                var versions = await GetVersionsAsync(runner, status, entry, cancel).ConfigureAwait(false);
                string latest = versions.Where(v => !v.Contains('-')).OrderByDescending(v => v, Comparer<string>.Create((a, b) => PackageVersionComparer.CompareKnown(a, b))).FirstOrDefault() ?? "";
                if (latest.Length > 0 && PackageVersionComparer.CompareKnown(latest, entry.Version) > 0)
                    updates.Add(entry with { NewVersion = latest });
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or JsonException or TaskCanceledException)
            {
                incomplete = true;
                if (warn.Length == 0) warn = $"NuGet lookup failed for {entry.Id}: {ex.Message}";
            }
        }
        return new(Id, [.. updates], incomplete, warn);
    }

    public async Task<PackageDetails> GetDetailsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel)
    {
        try
        {
            string url = $"{NuGetSearchUrl}?q=packageid:{Uri.EscapeDataString(entry.Id)}&packageType=DotnetTool&take=1&semVerLevel=2.0.0";
            string json = await runner.HttpGetAsync(url, "application/json", cancel).ConfigureAwait(false);
            if (JsonNode.Parse(json) is JsonObject root && root["data"] is JsonArray data && data.Count > 0 && data[0] is JsonObject item)
            {
                string authors = item["authors"] is JsonArray a ? string.Join(", ", a.Select(x => x?.ToString())) : "";
                return new(entry.Id, PackageManagerId.DotNetTool, "nuget.org", entry.Name,
                    item["description"]?.ToString() ?? "", item["projectUrl"]?.ToString() ?? "",
                    authors, authors, item["licenseUrl"]?.ToString() ?? "",
                    entry.Version, item["version"]?.ToString() ?? entry.NewVersion, ".NET global tool");
            }
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or JsonException or TaskCanceledException) { }
        return new(entry.Id, PackageManagerId.DotNetTool, "nuget.org", entry.Name, InstalledVersion: entry.Version, AvailableVersion: entry.NewVersion);
    }

    public async Task<string[]> GetVersionsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel)
    {
        try
        {
            string url = $"{NuGetFlatUrl}/{Uri.EscapeDataString(entry.Id.ToLowerInvariant())}/index.json";
            string json = await runner.HttpGetAsync(url, "application/json", cancel).ConfigureAwait(false);
            if (JsonNode.Parse(json) is JsonObject root && root["versions"] is JsonArray arr)
                return arr.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).Reverse().ToArray();
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or JsonException or TaskCanceledException) { }
        return [];
    }

    public PackageProcessRequest BuildOperationRequest(PackageManagerStatus status, string packageId, PackageOperationKind operation, PackageOperationOptions options, string installedVersion = "")
    {
        if (!ValidatePackageId(packageId)) throw new ArgumentException("Invalid .NET Tool package ID: " + packageId);
        List<string> args =
        [
            "tool",
            operation switch
            {
                PackageOperationKind.Install => "install",
                PackageOperationKind.Update => "update",
                PackageOperationKind.Uninstall => "uninstall",
                _ => throw new ArgumentOutOfRangeException(nameof(operation)),
            },
            packageId,
            "--global",
        ];
        if (operation != PackageOperationKind.Uninstall)
        {
            if (!string.IsNullOrWhiteSpace(options.Version)) { args.Add("--version"); args.Add(options.Version.Trim()); }
            if (options.IncludePrerelease) args.Add("--prerelease");
            string arch = options.Architecture switch { PackageArch.X86 => "x86", PackageArch.X64 => "x64", PackageArch.Arm64 => "arm64", _ => "" };
            if (arch.Length > 0) { args.Add("--arch"); args.Add(arch); }
        }
        return new(Id, operation.ToString().ToLowerInvariant(), status.ExecutablePath, args, OutputEncoding: Encoding.UTF8, IsMutation: true, PackageId: packageId);
    }

    public PackageOperationResult ClassifyOperationResult(PackageOperationKind operation, PackageProcessResponse response)
    {
        string combined = ((response.Output ?? "") + "\n" + (response.Error ?? "")).Trim();
        return response.ExitCode == 0
            ? new(PackageOperationOutcome.Succeeded, 0, "Succeeded.", combined)
            : new(PackageOperationOutcome.Failed, response.ExitCode, $"dotnet tool exited with code {response.ExitCode}.", combined, RetryAsAdmin: true);
    }

    public bool NeedsElevation(PackageOperationKind operation, PackageOperationOptions options, PackageEntry entry = null) =>
        options.RunAsAdministrator;
}
