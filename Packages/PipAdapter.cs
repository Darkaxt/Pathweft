// Adapted from UniGetUI (MIT, Copyright (c) 2025 Martí Climent), src/UniGetUI.PackageEngine.Managers.Pip/Pip.cs@8890daef, Helpers/PipPkgOperationHelper.cs@8890daef, Generic.PyPI/PyPIIndexClient.cs@8890daef
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FileExplorer;

internal sealed partial class PipAdapter : IPackageManagerAdapter
{
    static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(120);
    static readonly HashSet<string> FalseIds = new(StringComparer.OrdinalIgnoreCase) { "", "WARNING:", "[notice]", "Package", "DEPRECATION:" };

    [GeneratedRegex(@"^pip\s+(?<ver>[0-9][^\s]*)\s+from\s+.*\(python\s+(?<py>[0-9.]+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex PipVersionRegex();

    public PackageManagerId Id => PackageManagerId.Pip;
    public string DisplayName => "pip";
    public string[] DefaultSources => ["PyPI"];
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
        && packageId.IndexOfAny(['"', '\'', '&', '|', ';', '<', '>', '`', '\r', '\n', '\t', '\\', '/', ' ']) < 0
        && !packageId.Contains("..", StringComparison.Ordinal);

    public async Task<PackageManagerStatus> DetectAsync(IPackageProcessRunner runner, CancellationToken cancel)
    {
        string py = runner.FindOnPath("python.exe") ?? runner.FindOnPath("python3.exe");
        if (string.IsNullOrEmpty(py))
            return new(Id, DisplayName, PackageManagerState.NotFound, Sources: DefaultSources);

        var res = await runner.RunAsync(new(Id, "version", py, ["-m", "pip", "--version"], OutputEncoding: Encoding.UTF8, Timeout: TimeSpan.FromSeconds(20)), cancel).ConfigureAwait(false);
        if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.Output))
            return new(Id, DisplayName, PackageManagerState.NotFound, Sources: DefaultSources, Error: res.Error.Trim());
        string line = res.Output.Trim().Split('\n')[0].Trim();
        var m = PipVersionRegex().Match(line);
        string ver = m.Success ? $"{m.Groups["ver"].Value} (Python {m.Groups["py"].Value})" : line;
        return new(Id, DisplayName, PackageManagerState.Ready, ver, py, DefaultSources);
    }

    public async Task<PackageListResult> SearchAsync(IPackageProcessRunner runner, PackageManagerStatus status, string query, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(query)) return new(Id, []);
        try
        {
            string json = await runner.HttpGetAsync("https://pypi.org/simple/", "application/vnd.pypi.simple.v1+json", cancel).ConfigureAwait(false);
            var entries = ParsePyPiSearch(json, query.Trim());
            return new(Id, entries);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or JsonException or TaskCanceledException)
        {
            return new(Id, [], true, "PyPI search failed: " + ex.Message);
        }
    }

    internal static PackageEntry[] ParsePyPiSearch(string json, string query)
    {
        List<string> prefix = [], sub = [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("projects", out var projects) && projects.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in projects.EnumerateArray())
                {
                    string name = p.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (name.Length == 0) continue;
                    if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) prefix.Add(name);
                    else if (name.Contains(query, StringComparison.OrdinalIgnoreCase)) sub.Add(name);
                }
            }
        }
        catch (JsonException) { }
        return prefix.Concat(sub).Take(20).Select(name => new PackageEntry(PackageManagerId.Pip, name, name, "latest", Source: "PyPI")).ToArray();
    }

    public async Task<PackageListResult> ListInstalledAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel)
    {
        var res = await runner.RunAsync(new(Id, "installed", status.ExecutablePath, ["-m", "pip", "list", "--format=columns"], OutputEncoding: Encoding.UTF8, Timeout: ListTimeout), cancel).ConfigureAwait(false);
        var (entries, malformed) = ParseColumns(res.Output ?? "", outdated: false);
        bool incomplete = res.TimedOut || res.ExitCode != 0 || malformed;
        return new(Id, entries, incomplete, incomplete ? (res.TimedOut ? "pip list timed out." : $"pip list exited with {res.ExitCode}.") : "");
    }

    public async Task<PackageListResult> ListUpdatesAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel)
    {
        var res = await runner.RunAsync(new(Id, "updates", status.ExecutablePath, ["-m", "pip", "list", "--outdated", "--format=columns"], OutputEncoding: Encoding.UTF8, Timeout: ListTimeout), cancel).ConfigureAwait(false);
        var (entries, malformed) = ParseColumns(res.Output ?? "", outdated: true);
        bool incomplete = res.TimedOut || res.ExitCode != 0 || malformed;
        return new(Id, entries, incomplete, incomplete ? (res.TimedOut ? "pip outdated timed out." : $"pip outdated exited with {res.ExitCode}.") : "");
    }

    internal static (PackageEntry[] Entries, bool Malformed) ParseColumns(string output, bool outdated)
    {
        List<PackageEntry> list = [];
        bool afterSep = false, malformed = false;
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (!afterSep) { if (line.StartsWith("---", StringComparison.Ordinal)) afterSep = true; continue; }
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (FalseIds.Contains(parts[0])) continue;
            if (outdated)
            {
                if (parts.Length < 3) { malformed = true; continue; }
                list.Add(new(PackageManagerId.Pip, parts[0], parts[0], parts[1], NewVersion: parts[2], Source: "PyPI"));
            }
            else
            {
                if (parts.Length < 2) { malformed = true; continue; }
                list.Add(new(PackageManagerId.Pip, parts[0], parts[0], parts[1], Source: "PyPI"));
            }
        }
        return ([.. list], malformed);
    }

    public async Task<PackageDetails> GetDetailsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel)
    {
        try
        {
            string json = await runner.HttpGetAsync($"https://pypi.org/pypi/{Uri.EscapeDataString(entry.Id)}/json", "application/json", cancel).ConfigureAwait(false);
            if (JsonNode.Parse(json) is JsonObject root && root["info"] is JsonObject info)
            {
                List<string> deps = [];
                if (info["requires_dist"] is JsonArray reqs)
                    foreach (var r in reqs) if (r != null) deps.Add(r.ToString());
                string url = "", hash = "";
                if (root["urls"] is JsonArray urls && urls.Count > 0 && urls[0] is JsonObject first)
                {
                    url = first["url"]?.ToString() ?? "";
                    hash = first["digests"]?["sha256"]?.ToString() ?? "";
                }
                return new(entry.Id, PackageManagerId.Pip, "PyPI", entry.Name,
                    info["summary"]?.ToString() ?? "", info["home_page"]?.ToString() ?? info["project_url"]?.ToString() ?? "",
                    info["author"]?.ToString() ?? "", info["author"]?.ToString() ?? "", info["license"]?.ToString() ?? "",
                    entry.Version, info["version"]?.ToString() ?? entry.NewVersion, "PyPI wheel/sdist", url, hash, "", [.. deps]);
            }
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or JsonException or TaskCanceledException) { }
        return new(entry.Id, PackageManagerId.Pip, "PyPI", entry.Name, InstalledVersion: entry.Version, AvailableVersion: entry.NewVersion);
    }

    public async Task<string[]> GetVersionsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel)
    {
        var res = await runner.RunAsync(new(Id, "versions", status.ExecutablePath, ["-m", "pip", "index", "versions", entry.Id], OutputEncoding: Encoding.UTF8, Timeout: TimeSpan.FromSeconds(30), PackageId: entry.Id), cancel).ConfigureAwait(false);
        foreach (string raw in (res.Output ?? "").Split('\n'))
        {
            int idx = raw.IndexOf("Available versions:", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
                return raw[(idx + "Available versions:".Length)..].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
        }
        return [];
    }

    public PackageProcessRequest BuildOperationRequest(PackageManagerStatus status, string packageId, PackageOperationKind operation, PackageOperationOptions options, string installedVersion = "")
    {
        if (!ValidatePackageId(packageId)) throw new ArgumentException("Invalid pip package ID: " + packageId);
        List<string> args = ["-m", "pip"];
        if (operation == PackageOperationKind.Uninstall)
        {
            args.AddRange(["uninstall", packageId, "--yes", "--no-input", "--no-color", "--no-cache"]);
        }
        else
        {
            args.Add("install");
            if (operation == PackageOperationKind.Update) args.Add("--upgrade");
            args.Add(string.IsNullOrWhiteSpace(options.Version) ? packageId : $"{packageId}=={options.Version.Trim()}");
            args.AddRange(["--no-input", "--no-color", "--no-cache"]);
            if (options.IncludePrerelease) args.Add("--pre");
            if (options.Scope == PackageScope.User) args.Add("--user");
        }
        return new(Id, operation.ToString().ToLowerInvariant(), status.ExecutablePath, args, OutputEncoding: Encoding.UTF8, IsMutation: true, PackageId: packageId);
    }

    public PackageOperationResult ClassifyOperationResult(PackageOperationKind operation, PackageProcessResponse response)
    {
        string combined = ((response.Output ?? "") + "\n" + (response.Error ?? "")).Trim();
        if (response.ExitCode == 0)
            return new(PackageOperationOutcome.Succeeded, 0, "Succeeded.", combined);
        if (combined.Contains("externally-managed-environment", StringComparison.OrdinalIgnoreCase))
            return new(PackageOperationOutcome.Failed, response.ExitCode, "Python environment is externally managed.", combined);
        if (combined.Contains("[WinError 32]", StringComparison.OrdinalIgnoreCase))
            return new(PackageOperationOutcome.Failed, response.ExitCode, "A package file is in use.", combined);
        bool perm = combined.Contains("PermissionError", StringComparison.OrdinalIgnoreCase) || combined.Contains("Access is denied", StringComparison.OrdinalIgnoreCase);
        return new(perm ? PackageOperationOutcome.NeedsAdmin : PackageOperationOutcome.Failed, response.ExitCode,
            perm ? "Administrator permission required." : $"pip exited with code {response.ExitCode}.", combined, RetryAsAdmin: true);
    }

    public bool NeedsElevation(PackageOperationKind operation, PackageOperationOptions options, PackageEntry entry = null) =>
        options.RunAsAdministrator;
}
