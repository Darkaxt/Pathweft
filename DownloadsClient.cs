using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace FileExplorer;

// DL-02..DL-09: client and lifecycle for the per-user downloads service (pathweft-downloadd.exe).
// Settings classes live in DownloadsSettings.cs.

internal sealed record DownloadModuleNote(string Module, string Note, string Replaces);

internal sealed record DownloadItem(
    string Gid, string Name, string Status, long TotalLength, long CompletedLength,
    long DownloadSpeed, long UploadSpeed, string Dir, string[] Files,
    string ErrorCode, string ErrorMessage, bool IsTorrent, string ModuleNote, long[] FileLengths = null, bool Stopping = false,
    string Unresolved = null, DownloadBlock Blocked = null, string FailureEpisode = null, DownloadSource From = null,
    long Again = 0, bool Returning = false, // DL-46: seconds until it is tried again by itself; Returning: engine error the service is bringing back
    string Unpack = null, // DL-29: what happened to the archive
    long Uploaded = 0, bool Seeding = false, bool WithAccount = false,
    int SelectedFileCount = 0, string InfoHash = null,
    string Chooses = null, // CHO-2: the torrent whose files are still to be chosen, the same for each of its rows
    DownloadTorrentFile[] TorrentFiles = null) // TORR-04: the chosen files without those taken off the list; null when it is no torrent or they are not known
{
    /// All files of the torrent; 0 when that is not known.
    internal int TorrentFileCount { get; init; }
    // Candidate rows come from the service's job choice map, not the engine's desktop chooser.
    internal int ProgramCandidates { get; init; }
    /// TORR-10: the torrent in TorBox this is a file of, and its path in there.
    internal DownloadSet Set { get; init; }
    internal string SetPath { get; init; }
    /// Presentation metadata only; it does not change the job state or which actions are allowed.
    internal string Phase { get; init; }
    internal string AutoTorrentSelection { get; init; }
    internal bool AutoTorrentHeld => AutoTorrentSelection != null;
    internal string DisplayPhase => Phase ?? (Status == "active" && From?.TorBox == true && DownloadsClient.IsJob(Gid) ? "remote_fetching" : null);
    internal bool HasDeadline => Blocked == null && Chooses == null
        && (Status is "active" or "waiting" or "sending") && (DisplayPhase is "retry" or "recheck");
    // Zero is due, not absent. Keep the existing positive waiting delay for older services.
    internal long? TriesAgainIn => HasDeadline || (Status == "waiting" && Again > 0) ? Again : null;
    internal bool PayloadRateUnknown { get; init; }
    internal long? GroupPayloadSpeed { get; init; }
    internal long PayloadSpeed => !PayloadRateUnknown && Status == "active" && Blocked == null && Chooses == null
        && DisplayPhase is not ("remote_fetching" or "remote_wait" or "retry" or "recheck") ? GroupPayloadSpeed ?? DownloadSpeed : 0;
    /// Why it stands still, in the most telling words.
    internal string Problem => Blocked?.Text ?? ErrorMessage;
    internal double Progress => TotalLength > 0 ? Percent(CompletedLength, TotalLength) : (Status == "complete" ? 100 : 0);

    /// 100 only when nothing is missing; one decimal is shown.
    internal static double Percent(long done, long of) => done >= of ? 100 : Math.Clamp(done * 100.0 / of, 0, 99.9);
    internal string FirstFile => Files.Length > 0 ? Files[0] : null;
}

internal sealed record DownloadGlobalStat(long DownloadSpeed, long UploadSpeed, int NumActive, int NumWaiting, int NumStopped);
internal sealed record DownloadListResult(List<DownloadItem> Items, bool Complete, string Error);
// Removed: the row is gone from the engine. Kept: files not deleted, each with the reason (not proven to be
// this download's output, or shared). Uncertain: a step was sent but its result is unknown (stop not confirmed,
// lost reply). Stopped: a running download was stopped by this call (a change even when the row stays).
internal sealed record DownloadDeleteResult(bool Removed, string[] Deleted, (string Path, string Error)[] Failed, string Error,
    (string Path, string Reason)[] Kept = null, bool Uncertain = false, bool Stopped = false)
{
    /// Of a torrent: each of its files by its number, and whether it is off the disk (#1011). Null for other downloads.
    internal (int Number, bool Deleted)[] Files { get; init; }

    /// Whether what this download had at `file` is gone; 0 for a download that is not told by files.
    internal bool Took(int file) => Files == null ? Deleted.Length > 0
        : file > 0 ? Files.Any(f => f.Number == file && f.Deleted) : Files.Length > 0 && Files.All(f => f.Deleted);
}

// An error the engine answered that does not prove the request was refused before it acted (#236).
internal sealed class DownloadEngineErrorException(string message) : JsonException(message);

internal sealed class DownloadUncertainOutcomeException(string message, Exception inner = null) : IOException(message, inner);

internal sealed partial class DownloadsClient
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
    internal DownloadBlocks Blocks { get; }

    internal DownloadsClient(string profileDir = null) { ProfileDir = profileDir ?? Settings.Dir; Blocks = new(this); }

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

    internal DownloadsSettings ReadSettings() => ReadSettingsMerged();

    internal void WriteSettings(DownloadsSettings settings) => WithSettingsLock(() =>
    {
        Directory.CreateDirectory(DownloadsDir);
        string tmp = SettingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOpts), new UTF8Encoding(false));
        File.Move(tmp, SettingsPath, overwrite: true);
        return true;
    });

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

    // UPDATE-06: setup takes the service's program away while it replaces it (SetupMutex in Pathweft.iss)
    internal static Func<bool> SetupRunning = () =>
    {
        try { if (!Mutex.TryOpenExisting(@"Global\PathweftSetup", out var setup)) return false; setup.Dispose(); return true; }
        catch (UnauthorizedAccessException) { return true; } // setup runs as administrator
        catch (IOException) { return false; }
    };

    internal async Task<bool> StartAsync(CancellationToken cancel = default)
    {
        string exe = ExecutablePath();
        if (!File.Exists(exe)) { LastError = SetupRunning() ? "Pathweft is being updated; downloads go on when that is done. Try again in a minute." : "Downloads service executable not found."; return false; }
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
            if (on && !File.Exists(SettingsPath)) UpdateSettings(_ => { });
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

    internal (int Port, string Secret, int Pid, string Engine, int? Resolver)? ReadRpcInfo()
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
            int? resolver = root.TryGetProperty("resolver", out var r)
                ? r.ValueKind == JsonValueKind.Number && r.TryGetInt32(out int resolved) && resolved is > 0 and <= 65535 ? resolved : 0
                : null; // a valid descriptor without this field is the pre-resolver format
            return (port, secret, pid, engine, resolver);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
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
    /// How many readings gave nothing, so that an answer made of several can say that a part is missing.
    internal int FailedReads { get; private set; }

    internal async Task<JsonElement?> CallReadAsync(string method, object[] extraParams = null, CancellationToken cancel = default, bool allowRestart = true)
    {
        var res = await ReadOrRecoverAsync(method, extraParams, cancel, allowRestart);
        if (res == null) FailedReads++;
        return res;
    }

    async Task<JsonElement?> ReadOrRecoverAsync(string method, object[] extraParams, CancellationToken cancel, bool allowRestart)
    {
        var (res, transportFailed) = await TryReadOnceAsync(method, extraParams, cancel);
        if (res != null || !transportFailed) return res;
#if DEBUG
        if (RpcReadOverrideForVerification != null) return null; // scripted silence never starts the real service
#endif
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

    static string Reason(Exception ex) => ex is TaskCanceledException ? $"no answer within {Http.Timeout.TotalSeconds:0} seconds" : ex.Message;

#if DEBUG
    /// Methods the service is taken not to answer in time.
    internal Func<string, bool> SilentForVerification;
    /// Write methods the service is taken to be stopped before sending.
    internal Func<string, bool> OfflineForVerification;
    /// Scripted read RPC answers for unit verification without a live engine.
    internal Func<string, object[], Task<JsonElement?>> RpcReadOverrideForVerification;
    /// Scripted write RPC answers for unit verification without a live engine.
    internal Func<string, object[], Task<JsonElement?>> RpcWriteOverrideForVerification;
    /// Override for whether the downloads service process is considered running in verification.
    internal bool? ServiceProcessRunningForVerification;
    internal static DownloadItem ParseItemForVerification(JsonElement el) => ParseItem(el, []);
#endif

    /// True when the downloads service process recorded in rpc.json is currently running.
    internal bool ServiceProcessRunning
    {
        get
        {
#if DEBUG
            if (ServiceProcessRunningForVerification is { } over) return over;
#endif
            var info = ReadRpcInfo();
            return info != null && IsDownloaddProcess(info.Value.Pid);
        }
    }

    async Task<(JsonElement? Result, bool TransportFailed)> TryReadOnceAsync(string method, object[] extraParams, CancellationToken cancel)
    {
#if DEBUG
        if (RpcReadOverrideForVerification != null)
        {
            var scripted = await RpcReadOverrideForVerification(method, extraParams ?? Array.Empty<object>());
            return (scripted, scripted == null);
        }
#endif
        var info = ReadRpcInfo();
        if (info == null || !IsDownloaddProcess(info.Value.Pid))
        {
            LastError = "The downloads service is not running.";
            return (null, true);
        }
        try
        {
#if DEBUG
            if (SilentForVerification?.Invoke(method) == true) throw new TaskCanceledException();
#endif
            var res = await CallRawAsync(info.Value.Port, info.Value.Secret, method, extraParams ?? Array.Empty<object>(), cancel);
            LastError = null;
            recoveryAttempts = 0;
            return (res, false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            LastError = Reason(ex);
            return (null, true);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            LastError = ex.Message;
            return (null, false);
        }
    }

    // #224: write calls never retry after dispatch; a lost reply throws DownloadUncertainOutcomeException.
    // unsaved: what to say when the engine did it but could not write it down.
    internal async Task<JsonElement?> CallWriteAsync(string method, object[] extraParams = null, CancellationToken cancel = default, string unsaved = null)
    {
#if DEBUG
        if (RpcWriteOverrideForVerification != null)
            return await RpcWriteOverrideForVerification(method, extraParams ?? Array.Empty<object>());
#endif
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
#if DEBUG
        if (OfflineForVerification?.Invoke(method) == true)
        {
            LastError = "The downloads service is not running.";
            return null;
        }
#endif
        JsonElement? result;
        try
        {
            result = await CallRawAsync(info.Value.Port, info.Value.Secret, method, extraParams ?? Array.Empty<object>(), cancel);
#if DEBUG
            if (SilentForVerification?.Invoke(method) == true) throw new TaskCanceledException();
#endif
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
            LastError = "Unknown outcome: " + Reason(ex);
            throw new DownloadUncertainOutcomeException("The downloads service reply was lost or unreadable; the outcome is unknown.", ex);
        }
        if (CheckpointMethods.Contains(method) && !await CheckpointSessionAsync(info.Value.Port, info.Value.Secret) && unsaved != null) throw new DownloadUncertainOutcomeException(unsaved);
        return result;
    }

    // #223: a user change is saved to the session file at once, so a crash or sign-out right after
    // a pause/resume/add/remove does not lose it. Best effort: the service also saves periodically.
    static readonly HashSet<string> CheckpointMethods = new(StringComparer.Ordinal)
    {
        "aria2.addUri", "aria2.addTorrent", "aria2.addMetalink", "aria2.pause", "aria2.unpause", "aria2.unpauseChosen",
        "aria2.pauseAll", "aria2.unpauseAll", "aria2.remove", "aria2.removeDownloadResult",
        "aria2.purgeDownloadResult", "aria2.changeOption", "aria2.changePosition"
    };

    async Task<bool> CheckpointSessionAsync(int port, string secret)
    {
#if DEBUG
        if (SilentForVerification?.Invoke("aria2.saveSession") == true) return false;
#endif
        try { await CallRawAsync(port, secret, "aria2.saveSession", Array.Empty<object>()); return true; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException or InvalidOperationException) { return false; }
    }

    // #222: validate JSON-RPC 2.0 envelope (id, result or error) on every call; reject redirects and invalid ports.
    internal static async Task<JsonElement?> CallRawAsync(int port, string secret, string method, object[] extraParams, CancellationToken cancel = default, HttpClient http = null)
    {
        if (port is <= 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        string reqId = Guid.NewGuid().ToString("N")[..12];
        var parameters = new object[(extraParams?.Length ?? 0) + 1];
        parameters[0] = "token:" + secret;
        if (extraParams != null) Array.Copy(extraParams, 0, parameters, 1, extraParams.Length);
        string payload = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = reqId, method, @params = parameters });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var resp = await (http ?? Http).PostAsync($"http://127.0.0.1:{port}/jsonrpc", content, cancel);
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

    static readonly string[] ListKeys =
    [
        "gid", "status", "totalLength", "completedLength", "uploadLength",
        "downloadSpeed", "uploadSpeed", "dir", "errorCode", "errorMessage",
        "bittorrent", "stopping", "seeder", "pathweftFiles", "pathweftChoose",
        "pathweftMark", "pathweftSize", "writtenFile", "infoHash",
        "followedBy", "following", "belongsTo", "pathweftPrivate"
    ];

    static bool MissingFileInfo(JsonElement arr)
    {
        foreach (var el in arr.EnumerateArray())
            if (!el.TryGetProperty("pathweftFiles", out _) && !el.TryGetProperty("files", out _))
                return true;
        return false;
    }

    // #231: page tellActive/tellWaiting/tellStopped until all rows are read; mark incomplete if a page fails.
    internal async Task<DownloadListResult> ListAllPagedAsync(CancellationToken cancel = default, bool allowRestart = true)
    {
        var active = await CallReadAsync("aria2.tellActive", [ListKeys], cancel, allowRestart);
        if (active is not { ValueKind: JsonValueKind.Array } first) return null;
        if (MissingFileInfo(first))
        {
            var retry = await CallReadAsync("aria2.tellActive", null, cancel, allowRestart: false);
            if (retry is not { ValueKind: JsonValueKind.Array } fullFirst) return null;
            first = fullFirst;
        }
        var modules = ReadModules();
        var list = new List<DownloadItem>();
        bool complete = true;
        string error = null;

        void AddArray(JsonElement arr)
        {
            // What only fetches the description of a torrent in a link list is that torrent's; it has its own row.
            foreach (var el in arr.EnumerateArray()) if (!el.TryGetProperty("belongsTo", out _)) list.Add(ParseItem(el, modules));
        }

        AddArray(first);

        async Task PageMethod(string method)
        {
            const int pageSize = 200;
            for (int offset = 0; ; offset += pageSize)
            {
                var page = await CallReadAsync(method, [offset, pageSize, ListKeys], cancel, allowRestart: false);
                if (page is not { ValueKind: JsonValueKind.Array } arr)
                {
                    complete = false;
                    error ??= LastError ?? $"Failed to read {method} at offset {offset}.";
                    break;
                }
                if (MissingFileInfo(arr))
                {
                    var retry = await CallReadAsync(method, [offset, pageSize], cancel, allowRestart: false);
                    if (retry is not { ValueKind: JsonValueKind.Array } fullArr)
                    {
                        complete = false;
                        error ??= LastError ?? $"Failed to read {method} at offset {offset}.";
                        break;
                    }
                    arr = fullArr;
                }
                int count = arr.GetArrayLength();
                AddArray(arr);
                if (count < pageSize) break;
            }
        }

        await PageMethod("aria2.tellWaiting");
        await PageMethod("aria2.tellStopped");
        // DL-13, DL-14: files waiting for their link or for TorBox, and what the engine's rows came from.
        var known = await ReadJobsAsync(list, cancel);
        if (known.Error != null) { complete = false; error ??= known.Error; }
        var (merged, mergeError) = await OneListAsync(list, known, modules, cancel);
        list = merged;
        if (mergeError != null) { complete = false; error ??= mergeError; }
        if (complete) Blocks.Mark(list, known.GoingOn);
        return new DownloadListResult(list, complete, error);
    }

    internal async Task<List<DownloadItem>> ListAllAsync(CancellationToken cancel = default, bool allowRestart = true) =>
        (await ListAllPagedAsync(cancel, allowRestart))?.Items;

    internal async Task<DownloadItem> TellStatusAsync(string gid, CancellationToken cancel = default)
    {
        var read = await EngineStatusAsync(gid, cancel);
        var (item, err) = await GoesOnAsync(read == null ? null : await WithTorrentFilesAsync(read, cancel), cancel);
        if (err != null) { LastError = err; return null; }
        return item;
    }

    /// The engine's own word, for the steps that wait until a download has stopped.
    internal async Task<DownloadItem> EngineStatusAsync(string gid, CancellationToken cancel = default)
    {
        if (IsJob(gid))
        {
            var known = await ReadJobsAsync([], [], cancel);
            return known.Jobs.FirstOrDefault(j => j.Gid == gid) is { } job ? WithKept(job, known) : null;
        }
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

    /// A choice of its files that is still being carried out must not start it again, also after a restart: that is written down first (#639).
    /// lasting: that it is not saved is an error too; a pause of our own is taken back at once.
    internal async Task<JsonElement?> PauseAsync(string gid, CancellationToken cancel = default, bool lasting = true)
    {
        if (IsJob(gid)) return await PauseJobAsync(gid, true, cancel);
        bool held = (await CallLinksAsync("pathweft.hold", new { id = gid }, true, cancel)).GetProperty("held").GetInt32() > 0;
        return await PauseEngineAsync("aria2.pause", [gid], lasting ? "It is paused, but the downloads service could not write that down; after a restart it may go on." : null,
            held ? "The new choice of files does not start it by itself any more, but it may still run: " : null, cancel);
    }

    /// partly: what has changed already when the engine then pauses nothing; that is told and is no plain refusal (#643).
    async Task<JsonElement?> PauseEngineAsync(string method, object[] what, string unsaved, string partly, CancellationToken cancel)
    {
        JsonElement? r;
        try { r = await CallWriteAsync(method, what, cancel, unsaved); }
        catch (InvalidOperationException ex) when (partly != null) { throw new DownloadUncertainOutcomeException(partly + ex.Message); }
        if (r == null && partly != null) throw new DownloadUncertainOutcomeException(partly + LastError);
        return r;
    }
    /// Only what is paused; what the user resumes goes through ResumeAsync.
    internal Task<JsonElement?> UnpauseAsync(string gid, CancellationToken cancel = default)
    {
        return IsJob(gid) ? PauseJobAsync(gid, false, cancel) : CallWriteAsync("aria2.unpause", [gid], cancel);
    }
    /// CHO-2, #766: every resume that is not the user's start of one row. The engine decides in one step: true when the files are still to be chosen
    /// and nothing was changed.
    internal async Task<bool> UnpauseChosenAsync(string gid, CancellationToken cancel = default) =>
        (await CallWriteAsync("aria2.unpauseChosen", [gid], cancel) ?? throw new InvalidOperationException(LastError ?? "The downloads service did not answer.")).GetProperty("left").GetBoolean();
    internal async Task<JsonElement?> PauseAllAsync(CancellationToken cancel = default)
    {
        var waiting = await PauseJobAsync(null, true, cancel); // refused: nothing is changed, the engine's downloads neither (#490)
        string partly = null;
        if (waiting is { } w)
        {
            if (w.TryGetProperty("error", out var error)) throw new DownloadUncertainOutcomeException(error.GetString() + ".");
            // Those that wait for an address or for TorBox are paused already, and a choice of files starts nothing any more: that is not nothing.
            if (w.GetProperty("changed").GetInt32() + w.GetProperty("held").GetInt32() > 0) partly = "Those that wait for an address or for TorBox are paused, and a new choice of files starts nothing by itself any more; what the engine has may still run: ";
        }
        return await PauseEngineAsync("aria2.pauseAll", null, "All are paused, but the downloads service could not write that down; after a restart some may go on.", partly, cancel);
    }
    internal Task<JsonElement?> RemoveAsync(string gid, CancellationToken cancel = default) => CallWriteAsync("aria2.remove", [gid], cancel);
    internal Task<JsonElement?> RemoveResultAsync(string gid, CancellationToken cancel = default) => CallWriteAsync("aria2.removeDownloadResult", [gid], cancel);
    internal Task<JsonElement?> ChangeOptionAsync(string gid, Dictionary<string, string> options, CancellationToken cancel = default) => CallWriteAsync("aria2.changeOption", [gid, options], cancel);
    internal Task<JsonElement?> ChangeGlobalOptionAsync(Dictionary<string, string> options, CancellationToken cancel = default) => CallWriteAsync("aria2.changeGlobalOption", [options], cancel);
    internal Task<JsonElement?> GetGlobalOptionAsync(CancellationToken cancel = default) => CallReadAsync("aria2.getGlobalOption", null, cancel);
    internal Task<JsonElement?> GetOptionAsync(string gid, CancellationToken cancel = default) => CallReadAsync("aria2.getOption", [gid], cancel);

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
        const string engineWord = "Recoverable error: ";
        if (errMsg.StartsWith(engineWord, StringComparison.Ordinal)) errMsg = errMsg[engineWord.Length..];
        bool isTorrent = el.TryGetProperty("bittorrent", out var bt) && bt.ValueKind == JsonValueKind.Object;
        var files = new List<string>();
        var lengths = new List<long>();
        int totalFileCount = 0, selectedFileCount = 0;
        long selectedTotal = 0, selectedDone = 0;
        bool hasSelectedTotals = false;
        string name = null, address = null;
        if (isTorrent && bt.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object)
            name = Str(info, "name");
        if (el.TryGetProperty("files", out var fl) && fl.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in fl.EnumerateArray())
            {
                totalFileCount++;
                string p = Str(f, "path");
                if (address == null && f.TryGetProperty("uris", out var given) && given.ValueKind == JsonValueKind.Array && given.GetArrayLength() > 0) address = Str(given[0], "uri");
                bool selected = !f.TryGetProperty("selected", out var sel) || sel.ValueKind != JsonValueKind.String || sel.GetString() != "false";
                if (selected)
                {
                    selectedFileCount++;
                    long fLen = ParseLong(f, "length", -1);
                    if (fLen > 0) selectedTotal += fLen;
                    selectedDone += ParseLong(f, "completedLength");
                }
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
                        if (string.IsNullOrEmpty(name)) name = DownloadSource.Shown(u);
                    }
                }
            }
            hasSelectedTotals = selectedFileCount > 0 && selectedFileCount < totalFileCount;
        }
        else if (el.TryGetProperty("pathweftFiles", out var pf) && pf.ValueKind == JsonValueKind.Object)
        {
            totalFileCount = (int)ParseLong(pf, "count");
            selectedFileCount = (int)ParseLong(pf, "selectedCount");
            bool hasSelected = pf.TryGetProperty("selected", out var selArr) && selArr.ValueKind == JsonValueKind.Array;
            if (hasSelected)
            {
                foreach (var sf in selArr.EnumerateArray())
                {
                    long sfLen = ParseLong(sf, "length", -1);
                    if (sfLen > 0) selectedTotal += sfLen;
                    selectedDone += ParseLong(sf, "completedLength");
                    string sp = Str(sf, "path");
                    if (!string.IsNullOrEmpty(sp))
                    {
                        files.Add(sp);
                        lengths.Add(sfLen);
                        name ??= Path.GetFileName(sp);
                    }
                }
                hasSelectedTotals = selectedFileCount > 0 && selectedFileCount < totalFileCount;
            }
            if (pf.TryGetProperty("first", out var f) && f.ValueKind == JsonValueKind.Object)
            {
                string p = Str(f, "path");
                if (address == null && f.TryGetProperty("uris", out var given) && given.ValueKind == JsonValueKind.Array && given.GetArrayLength() > 0) address = Str(given[0], "uri");
                if (!string.IsNullOrEmpty(p))
                {
                    if (!hasSelected)
                    {
                        files.Add(p);
                        lengths.Add(ParseLong(f, "length", -1));
                    }
                    name ??= Path.GetFileName(p);
                }
                else if (name == null && f.TryGetProperty("uris", out var uris) && uris.ValueKind == JsonValueKind.Array && uris.GetArrayLength() > 0)
                {
                    string u = Str(uris[0], "uri");
                    if (!string.IsNullOrEmpty(u))
                    {
                        if (Uri.TryCreate(u, UriKind.Absolute, out var parsed))
                            name = Path.GetFileName(parsed.LocalPath);
                        if (string.IsNullOrEmpty(name)) name = DownloadSource.Shown(u);
                    }
                }
            }
        }
        if (hasSelectedTotals)
        {
            // #822: partial torrent selection shows selected size and progress in list/program/agent views; Details keeps whole-torrent totals.
            total = selectedTotal;
            done = selectedTotal > 0 ? Math.Min(selectedDone, selectedTotal) : selectedDone;
        }
        if (string.IsNullOrEmpty(name)) name = gid;
        string note = modules.TryGetValue(gid, out var mod) ? mod.Note : "";
        bool choose = Str(el, "pathweftChoose") == "true";
        if (string.IsNullOrEmpty(note) && choose) note = "Choose files";
        // #863: of a torrent that has not started the address is a tracker's, which may hold the user's key.
        bool ofTorrent = isTorrent || Str(el, "infoHash") is { Length: > 0 } || Str(el, "pathweftPrivate") == "true";
        return new DownloadItem(gid, name, status, total, done, down, up, dir, files.ToArray(), errCode, errMsg, isTorrent, note, lengths.ToArray(), Str(el, "stopping") == "true", Uploaded: ParseLong(el, "uploadLength"), Seeding: Str(el, "seeder") == "true",
            From: ofTorrent ? DownloadSource.Torrent : DownloadSource.Of(address),
            SelectedFileCount: selectedFileCount, InfoHash: Str(el, "infoHash"), Chooses: choose ? gid : null, TorrentFiles: ReadTorrentFiles(el, name, dir)) { TorrentFileCount = CountTorrentFiles(el) };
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
