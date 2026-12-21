using System.Diagnostics;
using System.IO;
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

    internal static string DefaultDir()
    {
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
    string ErrorCode, string ErrorMessage, bool IsTorrent, string ModuleNote)
{
    internal double Progress => TotalLength > 0 ? Math.Clamp(CompletedLength * 100.0 / TotalLength, 0, 100) : (Status == "complete" ? 100 : 0);
    internal string FirstFile => Files.Length > 0 ? Files[0] : null;
}

internal sealed record DownloadGlobalStat(long DownloadSpeed, long UploadSpeed, int NumActive, int NumWaiting, int NumStopped);

internal sealed class DownloadsClient
{
    internal const string RunValueName = "Pathweft Downloads";
    internal static string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal static readonly DownloadsClient Shared = new();

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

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
            return; // never touch the real Run key from an isolated test profile
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (key == null) return;
        if (on)
        {
            string exe = ExecutablePath();
            key.SetValue(RunValueName, $"\"{exe}\" run --profile \"{ProfileDir}\"");
        }
        else
        {
            key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
    }

    internal bool HasStartupEntry()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(RunValueName) is string s && !string.IsNullOrEmpty(s);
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
            if (await IsAliveAsync(cancel)) { LastError = null; return true; }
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
            return proc.ExitCode is 0 or 3;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            LastError = ex.Message;
            return false;
        }
    }

    internal async Task<bool> SetEnabledAsync(bool on, CancellationToken cancel = default)
    {
        Enabled = on;
        SetStartupEntry(on);
        if (on)
        {
            if (!File.Exists(SettingsPath)) WriteSettings(ReadSettings());
            return await StartAsync(cancel);
        }
        return await StopAsync(cancel);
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
            if (port <= 0 || string.IsNullOrEmpty(secret)) return null;
            return (port, secret, pid, engine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException)
        {
            return null;
        }
    }

    internal async Task<bool> IsAliveAsync(CancellationToken cancel = default)
    {
        var info = ReadRpcInfo();
        if (info == null) return false;
        if (info.Value.Pid > 0)
        {
            try { using var p = Process.GetProcessById(info.Value.Pid); if (p.HasExited) return false; }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
        try
        {
            var res = await CallRawAsync(info.Value.Port, info.Value.Secret, "aria2.getVersion", Array.Empty<object>(), cancel);
            return res.HasValue;
        }
        catch { return false; }
    }

    // Review Focus: stale rpc.json after a crash (dead port/pid) -> detect and restart if Enabled.
    internal async Task<JsonElement?> CallAsync(string method, object[] extraParams = null, CancellationToken cancel = default, bool allowRestart = true)
    {
        var info = ReadRpcInfo();
        if (info != null)
        {
            try
            {
                var res = await CallRawAsync(info.Value.Port, info.Value.Secret, method, extraParams ?? Array.Empty<object>(), cancel);
                if (res.HasValue) { LastError = null; return res; }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                LastError = ex.Message;
            }
        }
        if (allowRestart && Enabled)
        {
            if (await StartAsync(cancel))
            {
                info = ReadRpcInfo();
                if (info != null)
                {
                    try
                    {
                        var res = await CallRawAsync(info.Value.Port, info.Value.Secret, method, extraParams ?? Array.Empty<object>(), cancel);
                        if (res.HasValue) { LastError = null; return res; }
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
                    {
                        LastError = ex.Message;
                    }
                }
            }
        }
        return null;
    }

    internal static async Task<JsonElement?> CallRawAsync(int port, string secret, string method, object[] extraParams, CancellationToken cancel = default)
    {
        var parameters = new object[(extraParams?.Length ?? 0) + 1];
        parameters[0] = "token:" + secret;
        if (extraParams != null) Array.Copy(extraParams, 0, parameters, 1, extraParams.Length);
        string payload = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "pw", method, @params = parameters });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var resp = await Http.PostAsync($"http://127.0.0.1:{port}/jsonrpc", content, cancel);
        string body = await resp.Content.ReadAsStringAsync(cancel);
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {body}");
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
        {
            string msg = err.TryGetProperty("message", out var m) ? m.GetString() : "RPC error";
            throw new InvalidOperationException(msg);
        }
        return doc.RootElement.TryGetProperty("result", out var result) ? result.Clone() : null;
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
        var r = await CallAsync("aria2.getGlobalStat", null, cancel, allowRestart);
        if (r is not { ValueKind: JsonValueKind.Object } obj) return null;
        return new DownloadGlobalStat(
            ParseLong(obj, "downloadSpeed"),
            ParseLong(obj, "uploadSpeed"),
            (int)ParseLong(obj, "numActive"),
            (int)ParseLong(obj, "numWaiting"),
            (int)ParseLong(obj, "numStopped"));
    }

    internal async Task<List<DownloadItem>> ListAllAsync(CancellationToken cancel = default, bool allowRestart = true)
    {
        var active = await CallAsync("aria2.tellActive", null, cancel, allowRestart);
        if (active == null) return null;
        var waiting = await CallAsync("aria2.tellWaiting", [0, 200], cancel, false);
        var stopped = await CallAsync("aria2.tellStopped", [0, 200], cancel, false);
        var modules = ReadModules();
        var list = new List<DownloadItem>();
        void AddArray(JsonElement? arr)
        {
            if (arr is not { ValueKind: JsonValueKind.Array } a) return;
            foreach (var el in a.EnumerateArray()) list.Add(ParseItem(el, modules));
        }
        AddArray(active);
        AddArray(waiting);
        AddArray(stopped);
        return list;
    }

    internal async Task<DownloadItem> TellStatusAsync(string gid, CancellationToken cancel = default)
    {
        var r = await CallAsync("aria2.tellStatus", [gid], cancel);
        return r is { ValueKind: JsonValueKind.Object } obj ? ParseItem(obj, ReadModules()) : null;
    }

    internal async Task<string> AddUriAsync(string uri, Dictionary<string, string> options = null, CancellationToken cancel = default)
    {
        object[] args = options is { Count: > 0 } ? [new[] { uri }, options] : [new[] { uri }];
        var r = await CallAsync("aria2.addUri", args, cancel);
        return r?.ValueKind == JsonValueKind.String ? r.Value.GetString() : null;
    }

    internal async Task<string> AddTorrentFileAsync(string path, Dictionary<string, string> options = null, CancellationToken cancel = default)
    {
        string b64 = Convert.ToBase64String(await File.ReadAllBytesAsync(path, cancel));
        bool metalink = path.EndsWith(".metalink", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".meta4", StringComparison.OrdinalIgnoreCase);
        if (metalink)
        {
            object[] mArgs = options is { Count: > 0 } ? [b64, options] : [b64];
            var mr = await CallAsync("aria2.addMetalink", mArgs, cancel);
            return mr?.ValueKind == JsonValueKind.Array && mr.Value.GetArrayLength() > 0 ? mr.Value[0].GetString() : null;
        }
        object[] tArgs = options is { Count: > 0 } ? [b64, Array.Empty<string>(), options] : [b64];
        var tr = await CallAsync("aria2.addTorrent", tArgs, cancel);
        return tr?.ValueKind == JsonValueKind.String ? tr.Value.GetString() : null;
    }

    internal Task<JsonElement?> PauseAsync(string gid, CancellationToken cancel = default) => CallAsync("aria2.pause", [gid], cancel);
    internal Task<JsonElement?> UnpauseAsync(string gid, CancellationToken cancel = default) => CallAsync("aria2.unpause", [gid], cancel);
    internal Task<JsonElement?> PauseAllAsync(CancellationToken cancel = default) => CallAsync("aria2.pauseAll", null, cancel);
    internal Task<JsonElement?> UnpauseAllAsync(CancellationToken cancel = default) => CallAsync("aria2.unpauseAll", null, cancel);
    internal Task<JsonElement?> RemoveAsync(string gid, CancellationToken cancel = default) => CallAsync("aria2.remove", [gid], cancel);
    internal Task<JsonElement?> RemoveResultAsync(string gid, CancellationToken cancel = default) => CallAsync("aria2.removeDownloadResult", [gid], cancel);
    internal Task<JsonElement?> PurgeResultsAsync(CancellationToken cancel = default) => CallAsync("aria2.purgeDownloadResult", null, cancel);
    internal Task<JsonElement?> ChangeOptionAsync(string gid, Dictionary<string, string> options, CancellationToken cancel = default) => CallAsync("aria2.changeOption", [gid, options], cancel);
    internal Task<JsonElement?> ChangeGlobalOptionAsync(Dictionary<string, string> options, CancellationToken cancel = default) => CallAsync("aria2.changeGlobalOption", [options], cancel);
    internal Task<JsonElement?> GetGlobalOptionAsync(CancellationToken cancel = default) => CallAsync("aria2.getGlobalOption", null, cancel);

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
        string name = null;
        if (isTorrent && bt.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object)
            name = Str(info, "name");
        if (el.TryGetProperty("files", out var fl) && fl.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in fl.EnumerateArray())
            {
                string p = Str(f, "path");
                if (!string.IsNullOrEmpty(p))
                {
                    files.Add(p);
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
        return new DownloadItem(gid, name, status, total, done, down, up, dir, files.ToArray(), errCode, errMsg, isTorrent, note);
    }

    static string Str(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static long ParseLong(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n)) return n;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out long s)) return s;
        return 0;
    }
}
