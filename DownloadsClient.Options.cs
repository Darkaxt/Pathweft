using System.IO;
using System.Text;
using System.Text.Json;

namespace FileExplorer;

// DL-18, DL-19, DL-27: engine options catalogue, option validation, service state and restart over the resolver port.
internal sealed record EngineOption(
    string Name, string Type, string Default, string[] Values,
    double? Min, double? Max, string Description, string Group, bool Live);

internal sealed record DownloadsScheduleState(bool On, string Until);

internal sealed record DownloadsState(
    string[] Restart,
    Dictionary<string, string> Refused,
    DownloadsScheduleState Schedule,
    Dictionary<string, string> Notes,
    /// By site: why its account is not used (MEGA-R1).
    Dictionary<string, string> Accounts = null,
    Dictionary<string, string> AutoTorrentSelection = null)
{
    internal DownloadItem WithSelection(DownloadItem item) => AutoTorrentSelection?.TryGetValue(item.Gid, out var note) == true
        ? item with { AutoTorrentSelection = note } : item;
}

internal sealed partial class DownloadsClient
{
#if DEBUG
    internal Func<string, object, Task<JsonElement>> ResolverOverrideForVerification;
#endif

    async Task<JsonElement> CallOptionsRpcAsync(string method, object args, CancellationToken cancel)
    {
#if DEBUG
        if (ResolverOverrideForVerification != null) return await ResolverOverrideForVerification(method, args);
#endif
        return await CallLinksAsync(method, args, false, cancel);
    }

    internal string DamagedSettingsNotice { get; private set; }

    internal DownloadsSettings ReadSettingsMerged()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<DownloadsSettings>(File.ReadAllText(SettingsPath), JsonOpts);
                if (s != null) { s.Normalize(); return s; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        var fresh = new DownloadsSettings();
        fresh.Normalize();
        return fresh;
    }

    /// Cross-process lock for settings.json and paired Credential Manager entries (mutex first, then SettingsGate).
    /// Never await or call the service while holding this lock.
    internal T WithSettingsLock<T>(Func<T> body) =>
        AllowedPrograms.WithFileLock(@"Local\Pathweft.DownloadsSettings.", SettingsPath, "The settings are in use, try again", () =>
        {
            lock (SettingsGate) return body();
        });

    /// Reads the current settings.json strictly, applies mutate, and writes atomically.
    /// IOException/UnauthorizedAccessException fail without overwriting; JsonException preserves the damaged file as settings.damaged.json.
    internal DownloadsSettings UpdateSettings(Action<DownloadsSettings> mutate) =>
        WithSettingsLock(() => ChangeSettings(mutate));

    /// The Downloads page and Settings may change it at the same moment.
    static readonly object SettingsGate = new();

    DownloadsSettings ChangeSettings(Action<DownloadsSettings> mutate)
    {
        DownloadsSettings current = null;
        DamagedSettingsNotice = null;
        if (File.Exists(SettingsPath))
        {
            string raw = File.ReadAllText(SettingsPath); // throws IOException / UnauthorizedAccessException on locked/unreadable file
            try
            {
                current = JsonSerializer.Deserialize<DownloadsSettings>(raw, JsonOpts);
            }
            catch (JsonException)
            {
                string damagedPath = Path.Combine(DownloadsDir, "settings.damaged.json");
                File.Copy(SettingsPath, damagedPath, overwrite: true);
                DamagedSettingsNotice = "The previous settings file was damaged and kept as settings.damaged.json.";
                current = null;
            }
        }
        current ??= new DownloadsSettings();
        current.Normalize();
        mutate(current);
        current.Normalize();
        Directory.CreateDirectory(DownloadsDir);
        string tmp = SettingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(current, JsonOpts), new UTF8Encoding(false));
        File.Move(tmp, SettingsPath, overwrite: true);
        return current;
    }

    /// The engine gives a size's default in bytes; the page and its choices use the engine's other form, 20M.
    internal static string ShortSize(string bytes) =>
        !long.TryParse(bytes, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long n) || n == 0 ? bytes
        : n % (1L << 30) == 0 ? $"{n >> 30}G" : n % (1L << 20) == 0 ? $"{n >> 20}M" : n % 1024 == 0 ? $"{n >> 10}K" : bytes;

    internal async Task<EngineOption[]> EngineOptionsAsync(CancellationToken cancel = default)
    {
        var r = await CallOptionsRpcAsync("pathweft.engineOptions", new { }, cancel);
        var list = new List<EngineOption>();
        if (r.TryGetProperty("options", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var o in arr.EnumerateArray())
            {
                string[] values = o.TryGetProperty("values", out var v) && v.ValueKind == JsonValueKind.Array
                    ? v.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : [];
                double? min = o.TryGetProperty("min", out var mn) && mn.ValueKind == JsonValueKind.Number ? mn.GetDouble() : null;
                double? max = o.TryGetProperty("max", out var mx) && mx.ValueKind == JsonValueKind.Number ? mx.GetDouble() : null;
                bool live = !o.TryGetProperty("live", out var lv) || lv.ValueKind != JsonValueKind.False;
                string type = Str(o, "type") ?? "text", standard = Str(o, "default") ?? "";
                list.Add(new EngineOption(
                    Str(o, "name") ?? "",
                    type,
                    type == "size" ? ShortSize(standard) : standard,
                    values, min, max,
                    Str(o, "description") ?? "",
                    Str(o, "group") ?? "general",
                    live));
            }
        }
        return list.ToArray();
    }

    internal async Task<Dictionary<string, string>> CheckOptionsAsync(IReadOnlyDictionary<string, string> options, string scope = "engine", CancellationToken cancel = default)
    {
        var r = await CallOptionsRpcAsync("pathweft.checkOptions", new { options, scope }, cancel);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (r.TryGetProperty("errors", out var e) && e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject())
                errors[p.Name] = p.Value.GetString() ?? "Invalid value";
        return errors;
    }

    internal async Task<DownloadsState> StateAsync(CancellationToken cancel = default)
    {
        var r = await CallOptionsRpcAsync("pathweft.state", new { }, cancel);
        string[] restart = r.TryGetProperty("restart", out var rs) && rs.ValueKind == JsonValueKind.Array
            ? rs.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray() : [];
        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        if (r.TryGetProperty("refused", out var rf) && rf.ValueKind == JsonValueKind.Object)
            foreach (var p in rf.EnumerateObject()) refused[p.Name] = p.Value.GetString() ?? "";
        DownloadsScheduleState schedule = new(false, null);
        if (r.TryGetProperty("schedule", out var sc) && sc.ValueKind == JsonValueKind.Object)
            schedule = new(sc.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True, Str(sc, "until"));
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (r.TryGetProperty("notes", out var nt) && nt.ValueKind == JsonValueKind.Object)
            foreach (var p in nt.EnumerateObject()) notes[p.Name] = p.Value.GetString() ?? "";
        var accounts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (r.TryGetProperty("accounts", out var ac) && ac.ValueKind == JsonValueKind.Object)
            foreach (var p in ac.EnumerateObject()) accounts[p.Name] = p.Value.GetString() ?? "";
        var selected = new Dictionary<string, string>(StringComparer.Ordinal);
        if (r.TryGetProperty("auto_torrent_selection", out var selection) && selection.ValueKind == JsonValueKind.Object)
            foreach (var p in selection.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } note) selected[p.Name] = note;
        return new DownloadsState(restart, refused, schedule, notes, accounts, selected);
    }

    internal async Task<bool> RestartAsync(CancellationToken cancel = default)
    {
        await StopAsync(cancel);
        if (!await StartAsync(cancel)) return false;
        for (int i = 0; i < 20; i++)
        {
            if (await IsAliveAsync(cancel)) return true;
            await Task.Delay(250, cancel);
        }
        return await IsAliveAsync(cancel);
    }
}
