// Adapted from UniGetUI (MIT, Copyright (c) 2025 Martí Climent), src/UniGetUI.PackageEngine.Managers.Npm/Npm.cs@8890daef, Helpers/NpmPackageIdentifier.cs@8890daef, Helpers/NpmPkgOperationHelper.cs@8890daef
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

internal sealed class NpmAdapter : IPackageManagerAdapter
{
    static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(120);

    public PackageManagerId Id => PackageManagerId.Npm;
    public string DisplayName => "npm";
    public string[] DefaultSources => ["npm"];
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
        && packageId.IndexOfAny(['"', '\'', '&', '|', ';', '<', '>', '`', '\r', '\n', '\t', '\\', ' ']) < 0
        && !packageId.Contains("..", StringComparison.Ordinal);

    internal readonly record struct NpmId(string LocalName, string TargetName, bool IsAlias)
    {
        internal static NpmId Parse(string id)
        {
            int colon = id.IndexOf(':');
            if (colon <= 0) return new(id, id, false);
            string local = id[..colon];
            string rest = id[(colon + 1)..];
            int at = rest.LastIndexOf('@');
            string target = at > 0 ? rest[..at] : rest;
            return new(local, target, true);
        }

        internal string InstallSpec(string version) =>
            string.IsNullOrWhiteSpace(version)
                ? (IsAlias ? $"{LocalName}@npm:{TargetName}" : LocalName)
                : (IsAlias ? $"{LocalName}@npm:{TargetName}@{version}" : $"{LocalName}@{version}");
    }

    static string LocateExecutable(IPackageProcessRunner runner) =>
        runner.FindOnPath("npm.cmd") ?? runner.FindOnPath("npm.exe");

    static (string Exe, List<string> Prefix) WrapCmd(string exe)
    {
        if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
            return ("cmd.exe", ["/d", "/c", exe]);
        return (exe, []);
    }

    static PackageProcessRequest MakeRequest(string action, string exe, IEnumerable<string> args, TimeSpan? timeout = null, bool isMutation = false, string packageId = "")
    {
        var (launchExe, list) = WrapCmd(exe);
        list.AddRange(args);
        return new(PackageManagerId.Npm, action, launchExe, list,
            WorkingDirectory: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            OutputEncoding: Encoding.UTF8, Timeout: timeout, IsMutation: isMutation, PackageId: packageId);
    }

    public async Task<PackageManagerStatus> DetectAsync(IPackageProcessRunner runner, CancellationToken cancel)
    {
        string exe = LocateExecutable(runner);
        if (string.IsNullOrEmpty(exe))
            return new(Id, DisplayName, PackageManagerState.NotFound, Sources: DefaultSources);
        var res = await runner.RunAsync(MakeRequest("version", exe, ["--version"], TimeSpan.FromSeconds(20)), cancel).ConfigureAwait(false);
        string ver = (res.Output ?? "").Trim().Split('\n')[0].Trim();
        if (res.ExitCode != 0 || ver.Length == 0)
            return new(Id, DisplayName, PackageManagerState.NotFound, Sources: DefaultSources, Error: res.Error.Trim());
        return new(Id, DisplayName, PackageManagerState.Ready, ver, exe, DefaultSources);
    }

    internal static bool IsListingFailure(int exitCode, string output)
    {
        if (exitCode == 0) return false;
        if (string.IsNullOrWhiteSpace(output)) return true;
        try
        {
            if (JsonNode.Parse(output) is not JsonObject obj) return true;
            return obj["error"] is JsonObject err
                && (err["code"] != null || err["summary"] != null)
                && err["current"] == null && err["latest"] == null
                && err["code"]?.ToString() != "ELSPROBLEMS";
        }
        catch (JsonException) { return true; }
    }

    public async Task<PackageListResult> SearchAsync(IPackageProcessRunner runner, PackageManagerStatus status, string query, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(query)) return new(Id, []);
        var res = await runner.RunAsync(MakeRequest("search", status.ExecutablePath, ["search", query.Trim(), "--json"], ListTimeout, packageId: query.Trim()), cancel).ConfigureAwait(false);
        var entries = ParseSearch(res.Output ?? "");
        bool incomplete = res.TimedOut || (res.ExitCode != 0 && entries.Length == 0);
        return new(Id, entries, incomplete, incomplete ? (res.TimedOut ? "npm search timed out." : res.Error.Trim()) : "");
    }

    internal static PackageEntry[] ParseSearch(string json)
    {
        List<PackageEntry> list = [];
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            var node = JsonNode.Parse(json);
            if (node is JsonArray arr)
            {
                foreach (var item in arr.OfType<JsonObject>()) AddSearchItem(item, list);
                return [.. list];
            }
        }
        catch (JsonException) { }
        // Tolerate newline-delimited JSON objects
        foreach (string line in json.Split('\n'))
        {
            string s = line.Trim();
            if (!s.StartsWith('{')) continue;
            try { if (JsonNode.Parse(s) is JsonObject obj) AddSearchItem(obj, list); }
            catch (JsonException) { }
        }
        return [.. list];
    }

    static void AddSearchItem(JsonObject obj, List<PackageEntry> list)
    {
        string name = obj["name"]?.ToString() ?? "";
        string ver = obj["version"]?.ToString() ?? "";
        string desc = obj["description"]?.ToString() ?? "";
        if (name.Length > 0) list.Add(new(PackageManagerId.Npm, name, name, ver, Source: "npm", Description: desc));
    }

    public async Task<PackageListResult> ListInstalledAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel)
    {
        var res = await runner.RunAsync(MakeRequest("installed", status.ExecutablePath, ["list", "--json", "--global", "--depth=0"], ListTimeout), cancel).ConfigureAwait(false);
        bool failed = res.TimedOut || IsListingFailure(res.ExitCode, res.Output);
        var entries = ParseInstalled(res.Output ?? "");
        return new(Id, entries, failed, failed ? (res.TimedOut ? "npm list timed out." : $"npm list exited with {res.ExitCode}.") : "");
    }

    internal static PackageEntry[] ParseInstalled(string json)
    {
        List<PackageEntry> list = [];
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root["dependencies"] is not JsonObject deps) return [];
            foreach (var kv in deps)
            {
                if (kv.Value is not JsonObject info) continue;
                string ver = info["version"]?.ToString() ?? "";
                string resolvedFrom = info["from"]?.ToString() ?? "";
                string id = kv.Key;
                if (resolvedFrom.Contains("npm:", StringComparison.OrdinalIgnoreCase))
                {
                    int idx = resolvedFrom.IndexOf("npm:", StringComparison.OrdinalIgnoreCase);
                    string target = resolvedFrom[(idx + 4)..];
                    id = $"{kv.Key}:{target}";
                }
                list.Add(new(PackageManagerId.Npm, id, kv.Key, ver, Source: "npm", Scope: "Global", IsGlobal: true));
            }
        }
        catch (JsonException) { }
        return [.. list];
    }

    public async Task<PackageListResult> ListUpdatesAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel)
    {
        var res = await runner.RunAsync(MakeRequest("updates", status.ExecutablePath, ["outdated", "--json", "--global"], ListTimeout), cancel).ConfigureAwait(false);
        bool failed = res.TimedOut || IsListingFailure(res.ExitCode, res.Output);
        var entries = ParseUpdates(res.Output ?? "");
        return new(Id, entries, failed, failed ? (res.TimedOut ? "npm outdated timed out." : $"npm outdated exited with {res.ExitCode}.") : "");
    }

    internal static PackageEntry[] ParseUpdates(string json)
    {
        List<PackageEntry> list = [];
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root) return [];
            foreach (var kv in root)
            {
                if (kv.Key == "error" || kv.Value is not JsonObject info) continue;
                string current = info["current"]?.ToString() ?? "";
                string latest = info["latest"]?.ToString() ?? "";
                if (current.Length == 0 || latest.Length == 0 || current == latest) continue;
                var parsed = NpmId.Parse(kv.Key);
                list.Add(new(PackageManagerId.Npm, kv.Key, parsed.LocalName, current, NewVersion: latest, Source: "npm", Scope: "Global", IsGlobal: true));
            }
        }
        catch (JsonException) { }
        return [.. list];
    }

    public async Task<PackageDetails> GetDetailsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel)
    {
        string regName = NpmId.Parse(entry.Id).TargetName;
        var res = await runner.RunAsync(MakeRequest("details", status.ExecutablePath, ["show", regName, "--json"], TimeSpan.FromSeconds(30), packageId: entry.Id), cancel).ConfigureAwait(false);
        try
        {
            if (JsonNode.Parse(res.Output ?? "") is JsonObject obj)
            {
                string author = obj["author"] is JsonObject ao ? ao["name"]?.ToString() ?? "" : obj["author"]?.ToString() ?? "";
                string tarball = obj["dist"]?["tarball"]?.ToString() ?? "";
                string integrity = obj["dist"]?["integrity"]?.ToString() ?? "";
                List<string> deps = [];
                if (obj["dependencies"] is JsonObject d) foreach (var kv in d) deps.Add($"{kv.Key} ({kv.Value})");
                return new(entry.Id, PackageManagerId.Npm, "npm", entry.Name,
                    obj["description"]?.ToString() ?? "", obj["homepage"]?.ToString() ?? "",
                    author, author, obj["license"]?.ToString() ?? "",
                    entry.Version, obj["version"]?.ToString() ?? entry.NewVersion,
                    "npm tarball", tarball, integrity, "", [.. deps]);
            }
        }
        catch (JsonException) { }
        return new(entry.Id, PackageManagerId.Npm, "npm", entry.Name, InstalledVersion: entry.Version, AvailableVersion: entry.NewVersion);
    }

    public async Task<string[]> GetVersionsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel)
    {
        string regName = NpmId.Parse(entry.Id).TargetName;
        var res = await runner.RunAsync(MakeRequest("versions", status.ExecutablePath, ["show", regName, "versions", "--json"], TimeSpan.FromSeconds(30), packageId: entry.Id), cancel).ConfigureAwait(false);
        try
        {
            if (JsonNode.Parse(res.Output ?? "") is JsonArray arr)
                return arr.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).Reverse().ToArray();
        }
        catch (JsonException) { }
        return [];
    }

    public PackageProcessRequest BuildOperationRequest(PackageManagerStatus status, string packageId, PackageOperationKind operation, PackageOperationOptions options, string installedVersion = "")
    {
        if (!ValidatePackageId(packageId)) throw new ArgumentException("Invalid npm package ID: " + packageId);
        var parsed = NpmId.Parse(packageId);
        List<string> args = operation switch
        {
            PackageOperationKind.Install => ["install", parsed.InstallSpec(options.Version), "--global"],
            PackageOperationKind.Update => ["install", parsed.InstallSpec(string.IsNullOrWhiteSpace(options.Version) ? "latest" : options.Version), "--global"],
            PackageOperationKind.Uninstall => ["uninstall", parsed.LocalName, "--global"],
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        return MakeRequest(operation.ToString().ToLowerInvariant(), status.ExecutablePath, args, isMutation: true, packageId: packageId);
    }

    public PackageOperationResult ClassifyOperationResult(PackageOperationKind operation, PackageProcessResponse response)
    {
        string combined = ((response.Output ?? "") + "\n" + (response.Error ?? "")).Trim();
        if (response.ExitCode == 0)
            return new(PackageOperationOutcome.Succeeded, 0, "Succeeded.", combined);
        bool perm = combined.Contains("EACCES", StringComparison.OrdinalIgnoreCase) || combined.Contains("EPERM", StringComparison.OrdinalIgnoreCase);
        return new(perm ? PackageOperationOutcome.NeedsAdmin : PackageOperationOutcome.Failed, response.ExitCode,
            perm ? "Administrator permission required." : $"npm exited with code {response.ExitCode}.", combined, RetryAsAdmin: true);
    }

    public bool NeedsElevation(PackageOperationKind operation, PackageOperationOptions options, PackageEntry entry = null) =>
        options.RunAsAdministrator;
}
