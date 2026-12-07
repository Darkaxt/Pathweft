// Adapted from UniGetUI (MIT, Copyright (c) 2025 Martí Climent), src/UniGetUI.PackageEngine.Managers.Cargo/Cargo.cs@8890daef, CargoListParsing.cs@8890daef, CratesIOClient.cs@8890daef, Helpers/CargoPkgOperationHelper.cs@8890daef
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FileExplorer;

internal sealed partial class CargoAdapter : IPackageManagerAdapter
{
    static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(120);

    [GeneratedRegex(@"^(?<id>[A-Za-z0-9_][A-Za-z0-9_-]*)\s+v(?<version>[0-9][A-Za-z0-9.+-]*)(?:\s+\((?<source>.*)\))?:$")]
    private static partial Regex InstallListLineRegex();

    [GeneratedRegex(@"^(?<id>[A-Za-z0-9_][A-Za-z0-9_-]*)\s*=\s*""(?<version>[^""]+)""(?:\s*#\s*(?<desc>.*))?$")]
    private static partial Regex SearchLineRegex();

    static bool IsCratesIo(string source) => source is null or ""
        or "registry+https://github.com/rust-lang/crates.io-index"
        or "registry+https://github.com/rust-lang/crates.io-index/"
        or "registry+https://index.crates.io/"
        or "registry+https://index.crates.io"
        or "sparse+https://index.crates.io/"
        or "registry+sparse+https://index.crates.io/";

    public PackageManagerId Id => PackageManagerId.Cargo;
    public string DisplayName => "Cargo";
    public string[] DefaultSources => ["crates.io"];
    public PackageCapabilities Capabilities => new(
        SupportsScope: false,
        SupportsArch: false,
        SupportsInteractive: false,
        SupportsSkipHash: false,
        SupportsPrerelease: false,
        SupportsVersions: true,
        SupportsAdmin: true,
        SupportsCustomVersion: true
    );

    public bool ValidatePackageId(string packageId) =>
        !string.IsNullOrWhiteSpace(packageId)
        && packageId.Length <= 200
        && !packageId.StartsWith('-')
        && packageId.IndexOfAny(['"', '\'', '&', '|', ';', '<', '>', '`', '\r', '\n', '\t', '\\', '/', ' ']) < 0
        && !packageId.Contains("..", StringComparison.Ordinal);

    static string LocateExecutable(IPackageProcessRunner runner)
    {
        string onPath = runner.FindOnPath("cargo.exe");
        if (!string.IsNullOrEmpty(onPath)) return onPath;
        string cargoHome = Environment.GetEnvironmentVariable("CARGO_HOME") is { Length: > 0 } ch
            ? ch : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cargo");
        string candidate = Path.Combine(cargoHome, "bin", "cargo.exe");
        return runner.FileExists(candidate) ? candidate : null;
    }

    public async Task<PackageManagerStatus> DetectAsync(IPackageProcessRunner runner, CancellationToken cancel)
    {
        string exe = LocateExecutable(runner);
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
        var res = await runner.RunAsync(new(Id, "search", status.ExecutablePath, ["search", "-q", "--color=never", "--", query.Trim()], OutputEncoding: Encoding.UTF8, Timeout: ListTimeout, PackageId: query.Trim()), cancel).ConfigureAwait(false);
        var entries = ParseSearch(res.Output ?? "");
        bool incomplete = res.TimedOut || res.ExitCode != 0;
        return new(Id, entries, incomplete, incomplete ? (res.TimedOut ? "Cargo search timed out." : res.Error.Trim()) : "");
    }

    internal static PackageEntry[] ParseSearch(string output)
    {
        List<PackageEntry> list = [];
        foreach (string raw in output.Split('\n'))
        {
            var m = SearchLineRegex().Match(raw.Trim());
            if (!m.Success) continue;
            string id = m.Groups["id"].Value, ver = m.Groups["version"].Value, desc = m.Groups["desc"].Success ? m.Groups["desc"].Value.Trim() : "";
            list.Add(new(PackageManagerId.Cargo, id, id, ver, Source: "crates.io", Description: desc));
        }
        return [.. list];
    }

    public async Task<PackageListResult> ListInstalledAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel)
    {
        var res = await runner.RunAsync(new(Id, "installed", status.ExecutablePath, ["install", "--list"], OutputEncoding: Encoding.UTF8, Timeout: ListTimeout), cancel).ConfigureAwait(false);
        var (entries, malformed) = ParseInstallList(res.Output ?? "");
        bool incomplete = res.TimedOut || res.ExitCode != 0 || malformed;
        return new(Id, entries, incomplete, incomplete ? (res.TimedOut ? "Cargo list timed out." : malformed ? "Cargo install --list contained unexpected lines." : $"Cargo exited with {res.ExitCode}.") : "");
    }

    internal static (PackageEntry[] Entries, bool Malformed) ParseInstallList(string output)
    {
        List<PackageEntry> list = [];
        bool malformed = false;
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length == 0 || char.IsWhiteSpace(line[0])) continue;
            var m = InstallListLineRegex().Match(line);
            if (!m.Success) { malformed = true; continue; }
            string id = m.Groups["id"].Value;
            string ver = m.Groups["version"].Value;
            string src = m.Groups["source"].Success ? m.Groups["source"].Value : null;
            bool crates = IsCratesIo(src);
            list.Add(new(PackageManagerId.Cargo, id, id, ver, Source: crates ? "crates.io" : src, IsNonCratesCargo: !crates));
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
            // Non-crates.io installs (git/path/custom registry) are listed in Installed but never offered updates (MAINT-52).
            if (entry.IsNonCratesCargo) continue;
            try
            {
                string json = await runner.HttpGetAsync($"https://crates.io/api/v1/crates/{Uri.EscapeDataString(entry.Id)}", "application/json", cancel).ConfigureAwait(false);
                string latest = ParseLatestCratesIoVersion(json);
                if (!string.IsNullOrEmpty(latest) && PackageVersionComparer.CompareKnown(latest, entry.Version) > 0)
                    updates.Add(entry with { NewVersion = latest });
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or JsonException or TaskCanceledException)
            {
                incomplete = true;
                if (warn.Length == 0) warn = $"crates.io lookup failed for {entry.Id}: {ex.Message}";
            }
        }
        return new(Id, [.. updates], incomplete, warn);
    }

    internal static string ParseLatestCratesIoVersion(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root["versions"] is not JsonArray versions) return "";
            string best = "";
            foreach (var v in versions.OfType<JsonObject>())
            {
                if (v["yanked"]?.GetValue<bool>() == true) continue;
                string num = v["num"]?.ToString() ?? "";
                if (num.Length == 0 || num.Contains('-')) continue; // newest stable non-yanked
                if (best.Length == 0 || PackageVersionComparer.CompareKnown(num, best) > 0) best = num;
            }
            return best;
        }
        catch (JsonException) { return ""; }
    }

    public async Task<PackageDetails> GetDetailsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel)
    {
        if (entry.IsNonCratesCargo)
            return new(entry.Id, PackageManagerId.Cargo, entry.Source, entry.Name, "Installed from non-crates.io source.", InstalledVersion: entry.Version);
        try
        {
            string json = await runner.HttpGetAsync($"https://crates.io/api/v1/crates/{Uri.EscapeDataString(entry.Id)}", "application/json", cancel).ConfigureAwait(false);
            if (JsonNode.Parse(json) is JsonObject root && root["crate"] is JsonObject crate)
            {
                var firstVer = (root["versions"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault();
                return new(entry.Id, PackageManagerId.Cargo, "crates.io", entry.Name,
                    crate["description"]?.ToString() ?? "", crate["homepage"]?.ToString() ?? crate["repository"]?.ToString() ?? "",
                    "", "", firstVer?["license"]?.ToString() ?? "",
                    entry.Version, crate["max_stable_version"]?.ToString() ?? entry.NewVersion,
                    "Cargo source build", firstVer?["dl_path"] is { } dl ? "https://crates.io" + dl : "",
                    firstVer?["checksum"]?.ToString() ?? "");
            }
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or JsonException or TaskCanceledException) { }
        return new(entry.Id, PackageManagerId.Cargo, entry.Source, entry.Name, InstalledVersion: entry.Version, AvailableVersion: entry.NewVersion);
    }

    public async Task<string[]> GetVersionsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel)
    {
        if (entry.IsNonCratesCargo) return [];
        try
        {
            string json = await runner.HttpGetAsync($"https://crates.io/api/v1/crates/{Uri.EscapeDataString(entry.Id)}", "application/json", cancel).ConfigureAwait(false);
            if (JsonNode.Parse(json) is JsonObject root && root["versions"] is JsonArray versions)
                return versions.OfType<JsonObject>().Where(v => v["yanked"]?.GetValue<bool>() != true).Select(v => v["num"]?.ToString() ?? "").Where(s => s.Length > 0).ToArray();
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or JsonException or TaskCanceledException) { }
        return [];
    }

    public PackageProcessRequest BuildOperationRequest(PackageManagerStatus status, string packageId, PackageOperationKind operation, PackageOperationOptions options, string installedVersion = "")
    {
        if (!ValidatePackageId(packageId)) throw new ArgumentException("Invalid Cargo package ID: " + packageId);
        List<string> args = operation switch
        {
            PackageOperationKind.Install => ["install", packageId, "--locked"],
            PackageOperationKind.Update => ["install", packageId, "--locked", "--force"],
            PackageOperationKind.Uninstall => ["uninstall", packageId],
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        if (operation != PackageOperationKind.Uninstall && !string.IsNullOrWhiteSpace(options.Version))
        { args.Add("--version"); args.Add(options.Version.Trim()); }
        return new(Id, operation.ToString().ToLowerInvariant(), status.ExecutablePath, args, OutputEncoding: Encoding.UTF8, IsMutation: true, PackageId: packageId);
    }

    public PackageOperationResult ClassifyOperationResult(PackageOperationKind operation, PackageProcessResponse response)
    {
        string combined = ((response.Output ?? "") + "\n" + (response.Error ?? "")).Trim();
        return response.ExitCode == 0
            ? new(PackageOperationOutcome.Succeeded, 0, "Succeeded.", combined)
            : new(PackageOperationOutcome.Failed, response.ExitCode, $"Cargo exited with code {response.ExitCode}.", combined, RetryAsAdmin: true);
    }

    public bool NeedsElevation(PackageOperationKind operation, PackageOperationOptions options, PackageEntry entry = null) =>
        options.RunAsAdministrator;
}
