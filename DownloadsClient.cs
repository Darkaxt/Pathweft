using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace FileExplorer;

// DL-02..DL-09: client, settings and lifecycle for the per-user downloads service (pathweft-downloadd.exe).
internal sealed class DownloadsSettings
{
    [JsonPropertyName("dir")] public string Dir { get; set; } = DefaultDir();
    [JsonPropertyName("max_concurrent")] public int MaxConcurrent { get; set; } = 5;
    [JsonPropertyName("connections_per_server")] public int ConnectionsPerServer { get; set; } = 8;
    [JsonPropertyName("max_download_kbps")] public int MaxDownloadKbps { get; set; }
    [JsonPropertyName("max_upload_kbps")] public int MaxUploadKbps { get; set; }
    [JsonPropertyName("seeding")] public string Seeding { get; set; } = "none";
    [JsonPropertyName("byparr")] public DownloadsByparrSettings Byparr { get; set; } = new();
    [JsonPropertyName("agent")] public DownloadsAgentSettings Agent { get; set; } = new();

    // #238: honor the Windows Downloads known folder (SHGetKnownFolderPath FOLDERID_Downloads).
    internal static string DefaultDir()
    {
        string known = MainWindow.DownloadsFolder();
        if (!string.IsNullOrWhiteSpace(known)) return known;
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrEmpty(user) ? Path.Combine(Settings.Dir, "Downloads") : Path.Combine(user, "Downloads");
    }
}

internal sealed class DownloadsByparrSettings
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("url")] public string Url { get; set; } = "http://localhost:8191";
}

internal sealed record DownloadModuleNote(string Module, string Note, string Replaces);

internal sealed record DownloadItem(
    string Gid, string Name, string Status, long TotalLength, long CompletedLength,
    long DownloadSpeed, long UploadSpeed, string Dir, string[] Files,
    string ErrorCode, string ErrorMessage, bool IsTorrent, string ModuleNote, long[] FileLengths = null)
{
    internal double Progress => TotalLength > 0 ? Math.Clamp(CompletedLength * 100.0 / TotalLength, 0, 100) : (Status == "complete" ? 100 : 0);
    internal string FirstFile => Files.Length > 0 ? Files[0] : null;
}

internal sealed record DownloadGlobalStat(long DownloadSpeed, long UploadSpeed, int NumActive, int NumWaiting, int NumStopped);
internal sealed record DownloadListResult(List<DownloadItem> Items, bool Complete, string Error);
// Removed: the row is gone from the engine. Kept: files not deleted, each with the reason (not proven to be
// this download's output, or shared). Uncertain: a step was sent but its result is unknown (stop not confirmed,
// lost reply). Stopped: a running download was stopped by this call (a change even when the row stays).
internal sealed record DownloadDeleteResult(bool Removed, string[] Deleted, (string Path, string Error)[] Failed, string Error,
    (string Path, string Reason)[] Kept = null, bool Uncertain = false, bool Stopped = false);

// An error the engine answered that does not prove the request was refused before it acted (#236).
internal sealed class DownloadEngineErrorException(string message) : JsonException(message);

internal sealed class DownloadUncertainOutcomeException(string message, Exception inner = null) : IOException(message, inner);

internal sealed class DownloadsClient
{
    internal const string RunValueName = "Pathweft Downloads";
    internal static string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal static readonly DownloadsClient Shared = new();

    // #222: loopback-only transport, no proxy, no automatic redirects on secret-bearing POSTs.
    static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(5)
    };
    static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    int recoveryAttempts;
    internal string ProfileDir { get; }
    internal string DownloadsDir => Path.Combine(ProfileDir, "downloads");
    internal string RpcPath => Path.Combine(DownloadsDir, "rpc.json");
    internal string SettingsPath => Path.Combine(DownloadsDir, "settings.json");
    internal string EnabledPath => Path.Combine(DownloadsDir, "enabled.txt");
    internal string ModulesPath => Path.Combine(DownloadsDir, "modules.json");
    internal string LastError { get; private set; }

    internal DownloadsClient(string profileDir = null) => ProfileDir = profileDir ?? Settings.Dir;

    internal static string ExecutablePath()
    {
        string env = Environment.GetEnvironmentVariable("PATHWEFT_DOWNLOADD");
        if (!string.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env);
        return Path.Combine(AppContext.BaseDirectory, "services", "downloads", "pathweft-downloadd.exe");
    }

    internal bool Enabled
    {
        get
        {
            try { return File.Exists(EnabledPath) && File.ReadAllText(EnabledPath).Trim() == "1"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        set
        {
            Directory.CreateDirectory(DownloadsDir);
            File.WriteAllText(EnabledPath, value ? "1" : "0");
        }
    }

    internal DownloadsSettings ReadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<DownloadsSettings>(File.ReadAllText(SettingsPath), JsonOpts);
                if (s != null)
                {
                    s.Dir = string.IsNullOrWhiteSpace(s.Dir) ? DownloadsSettings.DefaultDir() : s.Dir;
                    s.MaxConcurrent = Math.Clamp(s.MaxConcurrent, 1, 16);
                    s.ConnectionsPerServer = Math.Clamp(s.ConnectionsPerServer, 1, 16);
                    s.MaxDownloadKbps = Math.Max(0, s.MaxDownloadKbps);
                    s.MaxUploadKbps = Math.Max(0, s.MaxUploadKbps);
                    if (s.Seeding is not ("none" or "ratio1" or "hour1")) s.Seeding = "none";
                    s.Byparr ??= new();
                    if (string.IsNullOrWhiteSpace(s.Byparr.Url)) s.Byparr.Url = "http://localhost:8191";
                    s.Agent ??= new();
                    return s;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new DownloadsSettings();
    }

    internal void WriteSettings(DownloadsSettings settings)
    {
        Directory.CreateDirectory(DownloadsDir);
        string tmp = SettingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOpts), new UTF8Encoding(false));
        File.Move(tmp, SettingsPath, overwrite: true);
    }

    // DL-03: HKCU Run value "Pathweft Downloads"; tests redirect RunKeyPath to HKCU\Software\Pathweft\Tests\<guid>\Run.
    internal void SetStartupEntry(bool on)
    {
        if (Settings.Profile != null && RunKeyPath.Equals(@"Software\Microsoft\Windows\CurrentVersion\Run", StringComparison.OrdinalIgnoreCase))
            return;
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (key == null) return;
        if (on) key.SetValue(RunValueName, $"\"{ExecutablePath()}\" run --profile \"{ProfileDir}\"");
        else key.DeleteValue(RunValueName, throwOnMissingValue: false);
    }

    internal bool HasStartupEntry()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(RunValueName) is string s && !string.IsNullOrEmpty(s);
    }

    // #218: start on normal app launch when Downloads is on and not running.
    internal async Task StartIfEnabledOnLaunchAsync(CancellationToken cancel = default)
    {
        if (!Enabled) return;
        if (!await IsAliveAsync(cancel)) await StartAsync(cancel);
    }

    internal async Task<bool> StartAsync(CancellationToken cancel = default)
    {
        string exe = ExecutablePath();
        if (!File.Exists(exe)) { LastError = "Downloads service executable not found."; return false; }
        Directory.CreateDirectory(DownloadsDir);
        if (await IsAliveAsync(cancel)) return true;
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        psi.ArgumentList.Add("run");
        psi.ArgumentList.Add("--profile");
        psi.ArgumentList.Add(ProfileDir);
        try
        {
            using var proc = Process.Start(psi);
            if (proc == null) { LastError = "Could not start the downloads service."; return false; }
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            LastError = ex.Message;
            return false;
        }
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline && !cancel.IsCancellationRequested)
        {
            if (await IsAliveAsync(cancel)) { LastError = null; recoveryAttempts = 0; return true; }
            await Task.Delay(150, cancel);
        }
        LastError ??= "The downloads service did not answer after starting.";
        return false;
    }

    internal async Task<bool> StopAsync(CancellationToken cancel = default)
    {
        string exe = ExecutablePath();
        if (!File.Exists(exe)) return true;
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        psi.ArgumentList.Add("stop");
        psi.ArgumentList.Add("--profile");
        psi.ArgumentList.Add(ProfileDir);
        try
        {
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(16));
            await proc.WaitForExitAsync(timeout.Token);
            if (proc.ExitCode is 0 or 3) return true;
            LastError = $"stop exited with code {proc.ExitCode}";
            return false;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            LastError = ex.Message;
            return false;
        }
    }

    // #219: every step's failure is reported (LastError), never swallowed; Off writes the flag first, so a
    // service that is still starting stops itself even when `stop` finds nothing to stop yet.
    internal async Task<bool> SetEnabledAsync(bool on, CancellationToken cancel = default)
    {
        try
        {
            Enabled = on;
            if (on && !File.Exists(SettingsPath)) WriteSettings(ReadSettings());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = "Could not save the Downloads setting: " + ex.Message;
            return false;
        }
        string startup = null;
        try { SetStartupEntry(on); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            startup = (on ? "Could not add the sign-in start entry: " : "Could not remove the sign-in start entry: ") + ex.Message;
        }
        bool ok = on ? await StartAsync(cancel) : await StopAsync(cancel);
        if (!ok && !on) LastError = "The downloads service did not stop" + (LastError == null ? "." : ": " + LastError);
        if (startup != null) { LastError = LastError == null || ok ? startup : LastError + " " + startup; return false; }
        return ok;
    }

    internal (int Port, string Secret, int Pid, string Engine)? ReadRpcInfo()
    {
        try
        {
            if (!File.Exists(RpcPath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(RpcPath));
            var root = doc.RootElement;
            int port = root.GetProperty("port").GetInt32();
            string secret = root.GetProperty("secret").GetString();
            int pid = root.TryGetProperty("pid", out var p) && p.TryGetInt32(out int v) ? v : 0;
            string engine = root.TryGetProperty("engine", out var e) ? e.GetString() : "";
            if (port is <= 0 or > 65535 || string.IsNullOrEmpty(secret)) return null;
            return (port, secret, pid, engine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException)
        {
            return null;
        }
    }

    // #222: verify rpc.json pid is alive and is pathweft-downloadd before sending secret-bearing RPCs.
    internal static bool IsDownloaddProcess(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.HasExited) return false;
            return p.ProcessName.Equals("pathweft-downloadd", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    internal async Task<bool> IsAliveAsync(CancellationToken cancel = default)
    {
        var info = ReadRpcInfo();
        if (info == null || !IsDownloaddProcess(info.Value.Pid)) return false;
        try
        {
            var res = await CallRawAsync(info.Value.Port, info.Value.Secret, "aria2.getVersion", Array.Empty<object>(), cancel);
            return res is { ValueKind: JsonValueKind.Object } v && v.TryGetProperty("version", out var ver)
                && ver.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(ver.GetString());
        }
        catch { return false; }
    }

    // #218, #224, #236: read calls may recover once per launch on stale rpc.json or transport failure; an
    // answered RPC error or a malformed reply is not recovered. Every failure returns null with LastError set.
    internal async Task<JsonElement?> CallReadAsync(string method, object[] extraParams = null, CancellationToken cancel = default, bool allowRestart = true)
    {
        var (res, transportFailed) = await TryReadOnceAsync(method, extraParams, cancel);
        if (res != null || !transportFailed) return res;
        if (allowRestart && Enabled && recoveryAttempts < 1 && !cancel.IsCancellationRequested)
        {
            recoveryAttempts++;
            string first = LastError;
            if (await StartAsync(cancel))
            {
                (res, _) = await TryReadOnceAsync(method, extraParams, cancel);
                return res;
            }
            LastError = LastError ?? first;
        }
        return null;
    }

    async Task<(JsonElement? Result, bool TransportFailed)> TryReadOnceAsync(string method, object[] extraParams, CancellationToken cancel)
    {
        var info = ReadRpcInfo();
        if (info == null || !IsDownloaddProcess(info.Value.Pid))
        {
            LastError = "The downloads service is not running.";
            return (null, true);
        }
        try
        {
            var res = await CallRawAsync(info.Value.Port, info.Value.Secret, method, extraParams ?? Array.Empty<object>(), cancel);
            LastError = null;
            recoveryAttempts = 0;
            return (res, false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            LastError = ex.Message;
            return (null, true);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            LastError = ex.Message;
            return (null, false);
        }
    }

    // #224: write calls never retry after dispatch; a lost reply throws DownloadUncertainOutcomeException.
    internal async Task<JsonElement?> CallWriteAsync(string method, object[] extraParams = null, CancellationToken cancel = default)
    {
        var info = ReadRpcInfo();
        if ((info == null || !IsDownloaddProcess(info.Value.Pid)) && Enabled && recoveryAttempts < 1 && !cancel.IsCancellationRequested)
        {
            recoveryAttempts++;
            await StartAsync(cancel);
            info = ReadRpcInfo();
        }
        if (info == null || !IsDownloaddProcess(info.Value.Pid))
        {
            LastError = "The downloads service is not running.";
            return null;
        }
        JsonElement? result;
        try
        {
            result = await CallRawAsync(info.Value.Port, info.Value.Secret, method, extraParams ?? Array.Empty<object>(), cancel);
            LastError = null;
            recoveryAttempts = 0;
        }
        catch (OperationCanceledException ex) when (cancel.IsCancellationRequested)
        {
            // The request may already have reached the service.
            LastError = "Unknown outcome: cancelled";
            throw new DownloadUncertainOutcomeException("The request was cancelled after it was sent; the outcome is unknown.", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            LastError = "Unknown outcome: " + ex.Message;
            throw new DownloadUncertainOutcomeException("The downloads service reply was lost or unreadable; the outcome is unknown.", ex);
        }
        if (CheckpointMethods.Contains(method)) await CheckpointSessionAsync(info.Value.Port, info.Value.Secret);
        return result;
    }

    // #223: a user change is saved to the session file at once, so a crash or sign-out right after
    // a pause/resume/add/remove does not lose it. Best effort: the service also saves periodically.
    static readonly HashSet<string> CheckpointMethods = new(StringComparer.Ordinal)
    {
        "aria2.addUri", "aria2.addTorrent", "aria2.addMetalink", "aria2.pause", "aria2.unpause",
        "aria2.pauseAll", "aria2.unpauseAll", "aria2.remove", "aria2.removeDownloadResult",
        "aria2.purgeDownloadResult", "aria2.changeOption"
    };

    static async Task CheckpointSessionAsync(int port, string secret)
    {
        try { await CallRawAsync(port, secret, "aria2.saveSession", Array.Empty<object>()); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException or InvalidOperationException) { }
    }

    // #222: validate JSON-RPC 2.0 envelope (id, result or error) on every call; reject redirects and invalid ports.
    internal static async Task<JsonElement?> CallRawAsync(int port, string secret, string method, object[] extraParams, CancellationToken cancel = default)
    {
        if (port is <= 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        string reqId = Guid.NewGuid().ToString("N")[..12];
        var parameters = new object[(extraParams?.Length ?? 0) + 1];
        parameters[0] = "token:" + secret;
        if (extraParams != null) Array.Copy(extraParams, 0, parameters, 1, extraParams.Length);
        string payload = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = reqId, method, @params = parameters });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var resp = await Http.PostAsync($"http://127.0.0.1:{port}/jsonrpc", content, cancel);
        if ((int)resp.StatusCode is >= 300 and < 400)
            throw new HttpRequestException($"Unexpected redirect HTTP {(int)resp.StatusCode} from loopback RPC");
        string body = await resp.Content.ReadAsStringAsync(cancel);
        JsonDocument parsed;
        try { parsed = JsonDocument.Parse(body); }
        catch (JsonException) when (!resp.IsSuccessStatusCode) { throw new HttpRequestException($"HTTP {(int)resp.StatusCode} without a JSON-RPC reply"); }
        using var doc = parsed;
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("jsonrpc", out var ver) || ver.ValueKind != JsonValueKind.String || ver.GetString() != "2.0")
            throw new JsonException("Invalid JSON-RPC 2.0 response envelope.");
        if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String || idEl.GetString() != reqId)
            throw new JsonException("Mismatched JSON-RPC response id.");
        bool hasErr = root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object;
        bool hasRes = root.TryGetProperty("result", out var result);
        // The engine answers errors with HTTP 400 and this correlated error object. Only the codes it uses before
        // acting (parse, request, method, params and its domain error 1) are refusals; an internal error can follow
        // a queued change that was not rolled back, so a caller that wrote treats it as an unknown outcome (#236).
        if (hasErr)
        {
            string msg = err.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : "RPC error";
            int? code = err.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out int ci) ? ci : null;
            if (code is 1 or -32700 or -32600 or -32601 or -32602) throw new InvalidOperationException(msg);
            throw new DownloadEngineErrorException($"The downloads service reported an internal error ({(code is int k ? k.ToString(System.Globalization.CultureInfo.InvariantCulture) : "no code")}): {msg}");
        }
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)resp.StatusCode} without an error object");
        if (!hasRes || result.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            throw new JsonException("JSON-RPC response contained neither a result nor an error.");
        return result.Clone();
    }

    internal Dictionary<string, DownloadModuleNote> ReadModules()
    {
        var map = new Dictionary<string, DownloadModuleNote>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(ModulesPath)) return map;
            using var doc = JsonDocument.Parse(File.ReadAllText(ModulesPath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return map;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                string mod = prop.Value.TryGetProperty("module", out var m) ? m.GetString() : "";
                string note = prop.Value.TryGetProperty("note", out var n) ? n.GetString() : "";
                string rep = prop.Value.TryGetProperty("replaces", out var r) ? r.GetString() : "";
                map[prop.Name] = new DownloadModuleNote(mod, note, rep);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return map;
    }

    internal async Task<DownloadGlobalStat> GetGlobalStatAsync(CancellationToken cancel = default, bool allowRestart = true)
    {
        var r = await CallReadAsync("aria2.getGlobalStat", null, cancel, allowRestart);
        if (r is not { ValueKind: JsonValueKind.Object } obj) return null;
        return new DownloadGlobalStat(
            ParseLong(obj, "downloadSpeed"),
            ParseLong(obj, "uploadSpeed"),
            (int)ParseLong(obj, "numActive"),
            (int)ParseLong(obj, "numWaiting"),
            (int)ParseLong(obj, "numStopped"));
    }

    // #231: page tellActive/tellWaiting/tellStopped until all rows are read; mark incomplete if a page fails.
    internal async Task<DownloadListResult> ListAllPagedAsync(CancellationToken cancel = default, bool allowRestart = true)
    {
        var active = await CallReadAsync("aria2.tellActive", null, cancel, allowRestart);
        if (active == null) return null;
        var modules = ReadModules();
        var list = new List<DownloadItem>();
        bool complete = true;
        string error = null;

        void AddArray(JsonElement arr)
        {
            foreach (var el in arr.EnumerateArray()) list.Add(ParseItem(el, modules));
        }

        if (active.Value.ValueKind == JsonValueKind.Array) AddArray(active.Value);

        async Task PageMethod(string method)
        {
            const int pageSize = 200;
            for (int offset = 0; ; offset += pageSize)
            {
                var page = await CallReadAsync(method, [offset, pageSize], cancel, allowRestart: false);
                if (page is not { ValueKind: JsonValueKind.Array } arr)
                {
                    complete = false;
                    error ??= LastError ?? $"Failed to read {method} at offset {offset}.";
                    break;
                }
                int count = arr.GetArrayLength();
                AddArray(arr);
                if (count < pageSize) break;
            }
        }

        await PageMethod("aria2.tellWaiting");
        await PageMethod("aria2.tellStopped");
        return new DownloadListResult(list, complete, error);
    }

    internal async Task<List<DownloadItem>> ListAllAsync(CancellationToken cancel = default, bool allowRestart = true) =>
        (await ListAllPagedAsync(cancel, allowRestart))?.Items;

    internal async Task<DownloadItem> TellStatusAsync(string gid, CancellationToken cancel = default)
    {
        var r = await CallReadAsync("aria2.tellStatus", [gid], cancel);
        return r is { ValueKind: JsonValueKind.Object } obj ? ParseItem(obj, ReadModules()) : null;
    }

    internal async Task<string> AddUriAsync(string uri, Dictionary<string, string> options = null, CancellationToken cancel = default)
    {
        object[] args = options is { Count: > 0 } ? [new[] { uri }, options] : [new[] { uri }];
        var r = await CallWriteAsync("aria2.addUri", args, cancel);
        return r?.ValueKind == JsonValueKind.String ? r.Value.GetString() : null;
    }

    internal async Task<string> AddTorrentFileAsync(string path, Dictionary<string, string> options = null, CancellationToken cancel = default)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Torrent or metalink file not found.", path);
        string b64 = Convert.ToBase64String(await File.ReadAllBytesAsync(path, cancel));
        bool metalink = path.EndsWith(".metalink", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".meta4", StringComparison.OrdinalIgnoreCase);
        if (metalink)
        {
            object[] mArgs = options is { Count: > 0 } ? [b64, options] : [b64];
            var mr = await CallWriteAsync("aria2.addMetalink", mArgs, cancel);
            return mr?.ValueKind == JsonValueKind.Array && mr.Value.GetArrayLength() > 0 ? mr.Value[0].GetString() : null;
        }
        object[] tArgs = options is { Count: > 0 } ? [b64, Array.Empty<string>(), options] : [b64];
        var tr = await CallWriteAsync("aria2.addTorrent", tArgs, cancel);
        return tr?.ValueKind == JsonValueKind.String ? tr.Value.GetString() : null;
    }

    internal Task<JsonElement?> PauseAsync(string gid, CancellationToken cancel = default) => CallWriteAsync("aria2.pause", [gid], cancel);
    internal Task<JsonElement?> UnpauseAsync(string gid, CancellationToken cancel = default) => CallWriteAsync("aria2.unpause", [gid], cancel);
    internal Task<JsonElement?> PauseAllAsync(CancellationToken cancel = default) => CallWriteAsync("aria2.pauseAll", null, cancel);
    internal Task<JsonElement?> UnpauseAllAsync(CancellationToken cancel = default) => CallWriteAsync("aria2.unpauseAll", null, cancel);
    internal Task<JsonElement?> RemoveAsync(string gid, CancellationToken cancel = default) => CallWriteAsync("aria2.remove", [gid], cancel);
    internal Task<JsonElement?> RemoveResultAsync(string gid, CancellationToken cancel = default) => CallWriteAsync("aria2.removeDownloadResult", [gid], cancel);
    internal Task<JsonElement?> PurgeResultsAsync(CancellationToken cancel = default) => CallWriteAsync("aria2.purgeDownloadResult", null, cancel);
    internal Task<JsonElement?> ChangeOptionAsync(string gid, Dictionary<string, string> options, CancellationToken cancel = default) => CallWriteAsync("aria2.changeOption", [gid, options], cancel);
    internal Task<JsonElement?> ChangeGlobalOptionAsync(Dictionary<string, string> options, CancellationToken cancel = default) => CallWriteAsync("aria2.changeGlobalOption", [options], cancel);
    internal Task<JsonElement?> GetGlobalOptionAsync(CancellationToken cancel = default) => CallReadAsync("aria2.getGlobalOption", null, cancel);
    internal Task<JsonElement?> GetOptionAsync(string gid, CancellationToken cancel = default) => CallReadAsync("aria2.getOption", [gid], cancel);

    // #225: files are deleted only after the engine confirms the download stopped, and only files proven to be
    // its own output by the engine's record: listed by this download and by no other, inside its folder, a plain
    // single-link file whose length fits the engine's length for it (exactly, once complete), with the .aria2
    // control file present while unfinished and absent once complete. The check and the deletion use one handle
    // (no-follow, no sharing), so the file checked is the file deleted. Everything else is kept and reported.
    internal async Task<DownloadDeleteResult> RemoveAndDeleteAsync(string gid, bool deleteFiles, CancellationToken cancel = default)
    {
        var item = await TellStatusAsync(gid, cancel);
        if (item == null) return new DownloadDeleteResult(false, [], [], LastError ?? "The download was not found.");

        bool stoppedNow = false;
        if (item.Status is "active" or "waiting" or "paused")
        {
            await RemoveAsync(gid, cancel);
            DownloadItem stopped = null;
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                cancel.ThrowIfCancellationRequested();
                var current = await TellStatusAsync(gid, cancel);
                if (current?.Status is "removed" or "complete" or "error") { stopped = current; break; }
                await Task.Delay(150, cancel);
            }
            if (stopped == null)
                return new DownloadDeleteResult(false, [], [], "Remove was sent but the download did not confirm that it stopped; its files were kept.", Uncertain: true);
            item = stopped;
            stoppedNow = true;
        }

        var deleted = new List<string>();
        var failed = new List<(string Path, string Error)>();
        var kept = new List<(string Path, string Reason)>();
        string err = null;
        if (deleteFiles)
        {
            var owned = await OwnedCandidatesAsync(item, cancel);
            if (owned == null) err = "Files were kept: the download list could not be read completely.";
            else
            {
                cancel.ThrowIfCancellationRequested();
                kept.AddRange(owned.Value.Skipped);
                string dirFinal = FinalDirectoryOrNull(item.Dir);
                foreach (var output in owned.Value.Outputs)
                {
                    if (dirFinal == null) { KeepOutput(kept, output, "the download folder could not be resolved"); continue; }
                    DeleteOutput(dirFinal, owned.Value.OtherIds, output, deleted, kept, failed);
                }
            }
        }

        bool cleared, uncertain = false;
        try { cleared = await RemoveResultAsync(gid, cancel) != null; }
        catch (DownloadUncertainOutcomeException ex) { LastError = ex.Message; cleared = false; uncertain = true; }
        catch (InvalidOperationException ex) { LastError = ex.Message; cleared = false; }
        var parts = new List<string>();
        if (stoppedNow) parts.Add("The download was stopped.");
        if (err != null) parts.Add(err);
        if (kept.Count > 0) parts.Add("Kept: " + string.Join("; ", kept.Select(k => $"{Path.GetFileName(k.Path)} ({k.Reason})")));
        if (failed.Count > 0) parts.Add("Could not delete: " + string.Join("; ", failed.Select(f => $"{Path.GetFileName(f.Path)} ({f.Error})")));
        if (!cleared) parts.Add("Its row " + (uncertain ? "may not have been cleared" : "could not be cleared") + (LastError == null ? "." : ": " + LastError));
        bool clean = cleared && err == null && kept.Count == 0 && failed.Count == 0;
        return new DownloadDeleteResult(cleared, deleted.ToArray(), failed.ToArray(), clean ? null : string.Join(" ", parts),
            kept.ToArray(), uncertain, stoppedNow);
    }

    // One output of a download: its payload with the engine's length for it, and while unfinished its .aria2
    // control file. Payload and control are checked together and deleted together, or both are kept.
    internal sealed record OwnedOutput(string Payload, long Expected, bool Complete, string Control);

    // The outputs that may be this download's own, and the files left alone with the reason. Never a path another
    // download lists, never outside its folder, never one whose length the engine did not give. Null when the
    // list of downloads could not be read in full.
    async Task<(List<OwnedOutput> Outputs, List<(string Path, string Reason)> Skipped, HashSet<(uint, uint, uint)> OtherIds)?> OwnedCandidatesAsync(DownloadItem item, CancellationToken cancel)
    {
        var outputs = new List<OwnedOutput>();
        var skipped = new List<(string Path, string Reason)>();
        // The same file listed by another download under another spelling (a junction, a mapped path) is found by
        // its volume and file ID, checked again on the deletion handle.
        var otherIds = new HashSet<(uint, uint, uint)>();
        if (item.Files.Length == 0) return (outputs, skipped, otherIds);
        var all = await ListAllPagedAsync(cancel, allowRestart: false);
        if (all == null || !all.Complete) return null;
        var others = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var other in all.Items)
        {
            if (other.Gid == item.Gid) continue;
            foreach (string f in other.Files)
            {
                string full = FullOrNull(f);
                if (full == null) continue;
                others.Add(full);
                others.Add(full + ".aria2");
                foreach (string path in new[] { full, full + ".aria2" })
                    if (FileId(path) is { } id) otherIds.Add(id);
            }
        }
        string dir = FullOrNull(item.Dir);
        string baseDir = dir == null ? null : WithSeparator(dir);
        bool complete = item.Status == "complete";
        for (int i = 0; i < item.Files.Length; i++)
        {
            string full = FullOrNull(item.Files[i]);
            if (full == null) { skipped.Add((item.Files[i] ?? "", "its path is not usable")); continue; }
            string control = full + ".aria2";
            // Missing is proven only when the lookup said "not found" on a drive that answers, and its folder is
            // there; a refused or failed lookup is unknown, and the pair is kept and named.
            var payloadState = FileVisibility.Probe(full, out _);
            var controlState = FileVisibility.Probe(control, out _);
            if (payloadState == FileVisibility.OnDisk.Unknown || controlState == FileVisibility.OnDisk.Unknown)
            {
                skipped.Add((full, "it could not be checked"));
                if (controlState != FileVisibility.OnDisk.Missing) skipped.Add((control, "it could not be checked"));
                continue;
            }
            bool hasPayload = payloadState == FileVisibility.OnDisk.Present, hasControl = controlState == FileVisibility.OnDisk.Present;
            if (!hasPayload && !hasControl)
            {
                if (!Directory.Exists(Path.GetDirectoryName(full))) skipped.Add((full, "its folder could not be reached"));
                continue;
            }
            void Skip(string reason)
            {
                if (hasPayload) skipped.Add((full, reason));
                if (hasControl) skipped.Add((control, reason));
            }
            if (baseDir == null || !full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase)) { Skip(baseDir == null ? "the download folder is not known" : "outside the download folder"); continue; }
            if (others.Contains(full) || others.Contains(control)) { Skip("another download lists it too"); continue; }
            long expected = item.FileLengths is { } lengths && i < lengths.Length ? lengths[i] : -1;
            if (expected < 0) { Skip("the service did not give its length"); continue; }
            // A finished download has no control file; an unfinished one keeps it next to its payload.
            if (complete && hasControl) { Skip("a finished download should have no control file"); continue; }
            if (!complete && !hasControl) { Skip("an unfinished download should have a control file"); continue; }
            if (!hasPayload) { Skip("its payload is missing"); continue; }
            outputs.Add(new OwnedOutput(full, expected, complete, complete ? null : control));
        }
        return (outputs, skipped, otherIds);
    }

    static void KeepOutput(List<(string Path, string Reason)> kept, OwnedOutput output, string reason)
    {
        kept.Add((output.Payload, reason));
        if (output.Control != null) kept.Add((output.Control, reason));
    }

    // One trailing separator, also for a drive root (a drive root already ends in one).
    internal static string WithSeparator(string path) => Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;

    // Volume and file ID of an existing file, links followed; null when it cannot be opened.
    static (uint Volume, uint High, uint Low)? FileId(string path)
    {
        using SafeFileHandle handle = CreateFile(path, 0x80u, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return null;
        return (info.Volume, info.IndexHigh, info.IndexLow);
    }

    internal static string FullOrNull(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    // The download folder as the file system resolves it (links followed), with a trailing separator.
    internal static string FinalDirectoryOrNull(string dir)
    {
        string full = FullOrNull(dir);
        if (full == null) return null;
        using SafeFileHandle handle = CreateFile(full, 0x80u, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        string final = FinalPath(handle);
        return final == null ? null : WithSeparator(final);
    }

    static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(1024);
        uint n = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
        if (n == 0) return null;
        if (n >= buffer.Capacity)
        {
            buffer = new StringBuilder((int)n + 1);
            n = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
            if (n == 0 || n >= buffer.Capacity) return null;
        }
        return buffer.ToString();
    }

    // Opens payload and control without following their own links and without sharing, checks both (plain
    // single-link files, resolved inside the download folder, control beside its payload, payload length equal
    // to the engine's once complete or within it while unfinished), then deletes both through those handles.
    // Anything not proven is kept and named; an open or delete failure is reported and the rest kept.
    static void DeleteOutput(string dirFinal, HashSet<(uint, uint, uint)> otherIds, OwnedOutput output, List<string> deleted, List<(string Path, string Reason)> kept, List<(string Path, string Error)> failed)
    {
        SafeFileHandle payload = null, control = null;
        try
        {
            payload = OpenForDelete(output.Payload);
            if (payload.IsInvalid)
            {
                failed.Add((output.Payload, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message));
                if (output.Control != null) kept.Add((output.Control, "kept with its payload"));
                return;
            }
            if (output.Control != null)
            {
                control = OpenForDelete(output.Control);
                if (control.IsInvalid)
                {
                    failed.Add((output.Control, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message));
                    kept.Add((output.Payload, "kept with its control file"));
                    return;
                }
            }
            string reason = CheckOwned(payload, dirFinal, otherIds, out string payloadFinal, out long length);
            if (reason == null && !(output.Complete ? length == output.Expected : length <= output.Expected))
                reason = "its size does not match the download";
            if (reason == null && control != null)
            {
                reason = CheckOwned(control, dirFinal, otherIds, out string controlFinal, out _);
                if (reason == null && !string.Equals(controlFinal, payloadFinal + ".aria2", StringComparison.OrdinalIgnoreCase))
                    reason = "its control file is not beside it";
            }
            if (reason != null) { KeepOutput(kept, output, reason); return; }
            bool disposition = true;
            if (!SetFileInformationByHandle(payload, 4, ref disposition, 1))
            {
                failed.Add((output.Payload, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message));
                if (output.Control != null) kept.Add((output.Control, "kept with its payload"));
                return;
            }
            deleted.Add(output.Payload);
            if (control != null)
            {
                if (SetFileInformationByHandle(control, 4, ref disposition, 1)) deleted.Add(output.Control);
                else failed.Add((output.Control, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message));
            }
        }
        finally
        {
            control?.Dispose();
            payload?.Dispose();
        }
    }

    // DELETE | FILE_READ_ATTRIBUTES, no sharing, open existing, open the link itself, backup semantics.
    static SafeFileHandle OpenForDelete(string path) => CreateFile(path, 0x10000u | 0x80u, 0, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);

    // Null when the handle is a plain single-link file resolved inside the folder; else why it is kept.
    static string CheckOwned(SafeFileHandle handle, string dirFinal, HashSet<(uint, uint, uint)> otherIds, out string final, out long length)
    {
        final = null; length = 0;
        if (!GetFileInformationByHandle(handle, out var info)) return "its details could not be read";
        length = ((long)info.HighSize << 32) | info.LowSize;
        if ((info.Attributes & (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 || info.Links != 1)
            return "it is a link or a folder";
        if (otherIds.Contains((info.Volume, info.IndexHigh, info.IndexLow))) return "another download lists it too";
        final = FinalPath(handle);
        if (final == null || !final.StartsWith(dirFinal, StringComparison.OrdinalIgnoreCase)) return "it resolves outside the download folder";
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileInformation { public uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, Volume, HighSize, LowSize, Links, IndexHigh, IndexLow; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetFileInformationByHandle(SafeFileHandle handle, int information, [MarshalAs(UnmanagedType.U1)] ref bool disposition, uint size);

    // DL-09: diagnostics ZIP holds the downloads count only (no URL, no file name).
    internal async Task<int> GetDiagnosticsCountAsync(CancellationToken cancel = default)
    {
        if (!Enabled) return 0;
        var stat = await GetGlobalStatAsync(cancel, allowRestart: false);
        return stat == null ? 0 : stat.NumActive + stat.NumWaiting + stat.NumStopped;
    }

    static DownloadItem ParseItem(JsonElement el, Dictionary<string, DownloadModuleNote> modules)
    {
        string gid = Str(el, "gid") ?? "";
        string status = Str(el, "status") ?? "";
        string dir = Str(el, "dir") ?? "";
        long total = ParseLong(el, "totalLength");
        long done = ParseLong(el, "completedLength");
        long down = ParseLong(el, "downloadSpeed");
        long up = ParseLong(el, "uploadSpeed");
        string errCode = Str(el, "errorCode") ?? "";
        string errMsg = Str(el, "errorMessage") ?? "";
        bool isTorrent = el.TryGetProperty("bittorrent", out var bt) && bt.ValueKind == JsonValueKind.Object;
        var files = new List<string>();
        var lengths = new List<long>();
        string name = null;
        if (isTorrent && bt.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object)
            name = Str(info, "name");
        if (el.TryGetProperty("files", out var fl) && fl.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in fl.EnumerateArray())
            {
                string p = Str(f, "path");
                bool selected = !f.TryGetProperty("selected", out var sel) || sel.ValueKind != JsonValueKind.String || sel.GetString() != "false";
                if (!string.IsNullOrEmpty(p))
                {
                    if (selected) { files.Add(p); lengths.Add(ParseLong(f, "length", -1)); }
                    name ??= Path.GetFileName(p);
                }
                else if (name == null && f.TryGetProperty("uris", out var uris) && uris.ValueKind == JsonValueKind.Array && uris.GetArrayLength() > 0)
                {
                    string u = Str(uris[0], "uri");
                    if (!string.IsNullOrEmpty(u))
                    {
                        if (Uri.TryCreate(u, UriKind.Absolute, out var parsed))
                            name = Path.GetFileName(parsed.LocalPath);
                        if (string.IsNullOrEmpty(name)) name = u;
                    }
                }
            }
        }
        if (string.IsNullOrEmpty(name)) name = gid;
        string note = modules.TryGetValue(gid, out var mod) ? mod.Note : "";
        return new DownloadItem(gid, name, status, total, done, down, up, dir, files.ToArray(), errCode, errMsg, isTorrent, note, lengths.ToArray());
    }

    static string Str(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static long ParseLong(JsonElement el, string prop, long fallback = 0)
    {
        if (!el.TryGetProperty(prop, out var v)) return fallback;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n)) return n;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long s)) return s;
        return fallback;
    }
}
