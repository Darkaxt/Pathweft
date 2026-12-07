using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace FileExplorer;

internal sealed record PackageProcessRequest(
    PackageManagerId Manager,
    string Action,
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory = "",
    Encoding OutputEncoding = null,
    IReadOnlyDictionary<string, string> Environment = null,
    TimeSpan? Timeout = null,
    bool IsMutation = false,
    string PackageId = ""
);

internal sealed record PackageProcessResponse(
    int ExitCode,
    string Output,
    string Error,
    bool TimedOut = false
);

internal interface IPackageProcessRunner
{
    Task<PackageProcessResponse> RunAsync(PackageProcessRequest request, CancellationToken cancel, Action<string> onOutput = null);
    Task<string> HttpGetAsync(string url, string accept, CancellationToken cancel);
    bool FileExists(string path);
    string FindOnPath(string fileName);
}

internal static class PackageRunner
{
    static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Pathweft/1.1");
        return client;
    }

#if DEBUG
    internal static string FixtureDirectoryForVerification;
    internal static readonly List<RecordedPackageMutation> RecordedMutationsForVerification = [];

    internal sealed record RecordedPackageMutation(
        PackageManagerId Manager,
        string Action,
        string Executable,
        string[] Arguments,
        string PackageId
    );

    internal static string ActiveFixtureDirectory =>
        !string.IsNullOrWhiteSpace(FixtureDirectoryForVerification)
            ? FixtureDirectoryForVerification
            : Environment.GetEnvironmentVariable("PATHWEFT_PACKAGES_FIXTURE");
#endif

    internal static IPackageProcessRunner Current
    {
        get
        {
#if DEBUG
            if (ActiveFixtureDirectory is { Length: > 0 } dir)
                return new FixturePackageProcessRunner(dir);
#endif
            return LivePackageProcessRunner.Instance;
        }
    }

    internal static Task<string> LiveHttpGetAsync(string url, string accept, CancellationToken cancel) =>
        SendHttpAsync(url, accept, cancel);

    static async Task<string> SendHttpAsync(string url, string accept, CancellationToken cancel)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(accept)) req.Headers.Accept.ParseAdd(accept);
        using var res = await Http.SendAsync(req, cancel).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
    }

    sealed class LivePackageProcessRunner : IPackageProcessRunner
    {
        internal static readonly LivePackageProcessRunner Instance = new();

        public async Task<PackageProcessResponse> RunAsync(PackageProcessRequest request, CancellationToken cancel, Action<string> onOutput = null)
        {
#if DEBUG
            if (!string.IsNullOrWhiteSpace(ActiveFixtureDirectory))
                throw new InvalidOperationException("Real package manager execution is forbidden while PATHWEFT_PACKAGES_FIXTURE is set: " + request.Executable);
#endif
            var encoding = request.OutputEncoding ?? Encoding.UTF8;
            var psi = new ProcessStartInfo(request.Executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = encoding,
                StandardErrorEncoding = encoding,
            };
            if (!string.IsNullOrWhiteSpace(request.WorkingDirectory) && Directory.Exists(request.WorkingDirectory))
                psi.WorkingDirectory = request.WorkingDirectory;
            foreach (string arg in request.Arguments)
                psi.ArgumentList.Add(arg);
            if (request.Environment != null)
                foreach (var (k, v) in request.Environment)
                    psi.Environment[k] = v;

            using var timeoutCts = request.Timeout.HasValue
                ? CancellationTokenSource.CreateLinkedTokenSource(cancel)
                : null;
            if (timeoutCts != null) timeoutCts.CancelAfter(request.Timeout.Value);
            var token = timeoutCts?.Token ?? cancel;

            try
            {
                var result = await MaintenanceProcess.RunCommand(psi, token, onOutput).ConfigureAwait(false);
                return new(result.ExitCode, result.Output, result.Error, false);
            }
            catch (OperationCanceledException) when (timeoutCts != null && !cancel.IsCancellationRequested)
            {
                return new(-1, "", $"Timed out after {(int)request.Timeout.Value.TotalSeconds} s.", true);
            }
        }

        public Task<string> HttpGetAsync(string url, string accept, CancellationToken cancel) =>
            LiveHttpGetAsync(url, accept, cancel);

        public bool FileExists(string path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);

        public string FindOnPath(string fileName)
        {
            foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(folder.Trim().Trim('"'), fileName);
                    if (Path.IsPathFullyQualified(candidate) && File.Exists(candidate))
                        return candidate;
                }
                catch (ArgumentException) { }
            }
            return null;
        }
    }

#if DEBUG
    // MAINT-62: DEBUG-only fake runner backed by an owned fixture directory.
    // Never launches a real package manager executable; records every mutation.
    sealed class FixturePackageProcessRunner(string directory) : IPackageProcessRunner
    {
        sealed record FixtureManifest(
            Dictionary<string, FixtureManagerData> Managers,
            Dictionary<string, string> Http
        );

        sealed record FixtureManagerData(
            bool Found,
            string Executable,
            string VersionOutput,
            int VersionExitCode,
            FixtureCommandResponse Installed,
            FixtureCommandResponse Updates,
            Dictionary<string, FixtureCommandResponse> Search,
            Dictionary<string, FixtureCommandResponse> Details,
            Dictionary<string, FixtureCommandResponse> Versions,
            Dictionary<string, FixtureCommandResponse> Mutations,
            FixtureCommandResponse DefaultMutation,
            string[] Sources
        );

        sealed record FixtureCommandResponse(
            int ExitCode = 0,
            string Stdout = "",
            string Stderr = "",
            bool TimedOut = false,
            int DelayMs = 0
        );

        FixtureManifest Load()
        {
            string manifestPath = Path.Combine(directory, "packages-fixture.json");
            if (!File.Exists(manifestPath))
                throw new FileNotFoundException("Packages fixture manifest not found: " + manifestPath);
            return JsonSerializer.Deserialize<FixtureManifest>(
                File.ReadAllText(manifestPath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }
            ) ?? throw new InvalidDataException("Invalid packages fixture manifest");
        }

        static string ManagerKey(PackageManagerId id) => id.ToString();

        public async Task<PackageProcessResponse> RunAsync(PackageProcessRequest request, CancellationToken cancel, Action<string> onOutput = null)
        {
            cancel.ThrowIfCancellationRequested();
            var manifest = Load();
            if (request.IsMutation)
            {
                var record = new RecordedPackageMutation(request.Manager, request.Action, request.Executable, request.Arguments.ToArray(), request.PackageId);
                lock (RecordedMutationsForVerification)
                    RecordedMutationsForVerification.Add(record);
                string logFile = Path.Combine(directory, "recorded-mutations.jsonl");
                File.AppendAllText(logFile, JsonSerializer.Serialize(record) + "\n");
            }

            if (manifest.Managers == null || !manifest.Managers.TryGetValue(ManagerKey(request.Manager), out var mgr))
                return new(1, "", "Manager not present in fixture: " + request.Manager);

            FixtureCommandResponse res = request.Action switch
            {
                "version" => new(mgr.VersionExitCode, mgr.VersionOutput ?? "", ""),
                "installed" => mgr.Installed ?? new(0, "", ""),
                "updates" => mgr.Updates ?? new(0, "", ""),
                "search" => LookupDict(mgr.Search, request.PackageId) ?? new(0, "", ""),
                "details" => LookupDict(mgr.Details, request.PackageId) ?? new(1, "", "Not found in fixture"),
                "versions" => LookupDict(mgr.Versions, request.PackageId) ?? new(0, "", ""),
                "install" or "update" or "uninstall" => LookupDict(mgr.Mutations, request.Action + ":" + request.PackageId)
                    ?? LookupDict(mgr.Mutations, request.PackageId)
                    ?? mgr.DefaultMutation
                    ?? new(0, $"Fixture {request.Action} succeeded for {request.PackageId}\n", ""),
                _ => new(0, "", ""),
            };

            if (res.DelayMs > 0)
                await Task.Delay(res.DelayMs, cancel).ConfigureAwait(false);
            if (res.TimedOut)
                return new(-1, res.Stdout ?? "", res.Stderr ?? "Timed out", true);
            if (!string.IsNullOrEmpty(res.Stdout) && onOutput != null)
                foreach (string line in res.Stdout.Split('\n'))
                    onOutput(line.TrimEnd('\r'));
            if (!string.IsNullOrEmpty(res.Stderr) && onOutput != null)
                foreach (string line in res.Stderr.Split('\n'))
                    onOutput(line.TrimEnd('\r'));
            return new(res.ExitCode, res.Stdout ?? "", res.Stderr ?? "", false);
        }

        static FixtureCommandResponse LookupDict(Dictionary<string, FixtureCommandResponse> dict, string key)
        {
            if (dict == null) return null;
            if (!string.IsNullOrEmpty(key) && dict.TryGetValue(key, out var exact)) return exact;
            if (dict.TryGetValue("*", out var wildcard)) return wildcard;
            return null;
        }

        public Task<string> HttpGetAsync(string url, string accept, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var manifest = Load();
            if (manifest.Http != null)
            {
                if (manifest.Http.TryGetValue(url, out var exact)) return Task.FromResult(exact);
                foreach (var (prefix, body) in manifest.Http)
                    if (prefix.EndsWith('*') && url.StartsWith(prefix[..^1], StringComparison.OrdinalIgnoreCase))
                        return Task.FromResult(body);
            }
            throw new HttpRequestException("Fixture HTTP URL not mocked: " + url);
        }

        public bool FileExists(string path)
        {
            var manifest = Load();
            if (manifest.Managers == null || string.IsNullOrWhiteSpace(path)) return false;
            return manifest.Managers.Values.Any(m => m.Found && string.Equals(m.Executable, path, StringComparison.OrdinalIgnoreCase));
        }

        public string FindOnPath(string fileName)
        {
            var manifest = Load();
            if (manifest.Managers == null) return null;
            foreach (var mgr in manifest.Managers.Values)
            {
                if (!mgr.Found || string.IsNullOrWhiteSpace(mgr.Executable)) continue;
                if (Path.GetFileName(mgr.Executable).Equals(fileName, StringComparison.OrdinalIgnoreCase))
                    return mgr.Executable;
            }
            return null;
        }
    }
#endif
}
