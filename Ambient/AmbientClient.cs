// AMB-01, AMB-07 (docs/AMBIENT.md): the light program is OpenRGB with the OpenRGB-Ambient plugin (OfficeControlServer.h, protocol 1).
// Pathweft's own engine (docs/AMBILIGHT.md, native/pathweft-lights) speaks the same and is asked first when it runs.
// OpenRGB publishes a pipe and a token in office-control.json beside its folder; one JSON object a line, answered with
// {"id","ok","result"} or {"id","ok":false,"error"}.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer.Ambient;

/// Never logged or shown: ToString leaves the token out.
internal sealed record AmbientEndpoint(string Pipe, string Token, int Pid)
{
    public override string ToString() => "light program " + Pid;
}

/// bound: made for one light program. When that one is gone, a request is refused in words instead of finding nobody.
/// instead: AMB-61, answers in place of a light program; nothing is sent.
internal sealed class AmbientClient(Func<AmbientEndpoint> find, bool bound = false, Func<JsonObject, JsonNode> instead = null)
{
    const int MaxAnswer = 8 * 1024 * 1024;
    internal const string NotAnswering = "The light program does not answer.", NotRunning = "The light program is not running.", IsStarting = "The light program is starting.";
    internal static AmbientClient Shared { get; private set; } = new(FindRunning);
    internal static TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2), ReplyTimeout = TimeSpan.FromSeconds(10), SignRetryWait = TimeSpan.FromSeconds(60);

    static readonly SemaphoreSlim saving = new(1, 1); // of all clients: each reads the settings, changes them and writes them back
    static readonly ConcurrentDictionary<AmbientEndpoint, LightSignCache> signCache = new();
    long next;

    sealed class LightSignCache
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal readonly ConcurrentDictionary<string, AmbientLightLeds?> Known = new();
        internal long RetryAfter;
    }

    /// Whether the last request found the light program.
    internal bool Running { get; private set; }

    /// AMB-61: the picture run asks one light program, and shows what is not there now without asking any.
    internal static void Use(Func<AmbientEndpoint> endpoint) => Shared = new(endpoint);
    internal static void Pretend(AmbientEndpoint at, Func<JsonObject, JsonNode> instead) => Shared = new(() => at, bound: true, instead);

#if DEBUG
    internal static void UseForVerification(Func<AmbientEndpoint> endpoint) => Shared = new(endpoint ?? FindRunning);
#endif

    /// The answer's result, or null when the light program is not running. A refusal, or an answer that did not come, throws
    /// InvalidOperationException with words for the user.
    /// only: this light program and no other that may have taken its place meanwhile.
    internal Task<JsonNode> AskAsync(JsonObject request, AmbientEndpoint only = null) => AskAsync(request, only, null);

    /// keep: is given the connection when the request was accepted, and closes it.
    internal Task<JsonNode> AskAsync(JsonObject request, Action<IDisposable> keep) => AskAsync(request, null, keep);

    async Task<JsonNode> AskAsync(JsonObject request, AmbientEndpoint only, Action<IDisposable> keep)
    {
        var at = only ?? await Task.Run(find).ConfigureAwait(false);
        Running = at != null;
        if (at == null) return null;
        if (instead != null) return instead(request);
        long id = Interlocked.Increment(ref next);
        request["id"] = id;
        request["token"] = at.Token;
        bool sent = false, held = false;
        var pipe = new NamedPipeClientStream(".", at.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync((int)ConnectTimeout.TotalMilliseconds).ConfigureAwait(false);
            if (!AdministratorSession.ServerPid(pipe, out uint owner) || owner != at.Pid)
            {
                Running = false;
                if (bound) throw new InvalidOperationException(NotAnswering);
                return null;
            }
            using var wait = new CancellationTokenSource(ReplyTimeout);
            var line = Encoding.UTF8.GetBytes(request.ToJsonString() + "\n");
            await pipe.WriteAsync(line, wait.Token).ConfigureAwait(false);
            sent = true;
            var answer = JsonNode.Parse(await ReadLineAsync(pipe, wait.Token).ConfigureAwait(false));
            if (answer.Whole("id", -1) != id) throw new IOException("another answer");
            if (!answer.Yes("ok")) throw new InvalidOperationException(answer.Text("error") is { Length: > 0 } why ? Sentence(why) : "The light program refused this.");
            if (keep != null) { held = true; keep(pipe); }
            return answer.At("result") ?? new JsonObject();
        }
        catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or JsonException)
        {
            throw new InvalidOperationException(error is UnauthorizedAccessException ? "Windows does not let Pathweft talk to the light program."
                : sent ? "The light program did not answer. It is not known whether the change was made." : NotAnswering, error);
        }
        finally
        {
            if (!held) pipe.Dispose();
            request.Remove("token");
        }
    }

    static async Task<string> ReadLineAsync(Stream pipe, CancellationToken cancel)
    {
        var text = new MemoryStream();
        var part = new byte[64 * 1024];
        while (true)
        {
            int n = await pipe.ReadAsync(part, cancel).ConfigureAwait(false);
            if (n == 0) throw new IOException("closed");
            int end = Array.IndexOf(part, (byte)'\n', 0, n);
            text.Write(part, 0, end < 0 ? n : end);
            if (end >= 0) return Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
            if (text.Length > MaxAnswer) throw new IOException("answer too long");
        }
    }

    internal static string Sentence(string text) => char.ToUpperInvariant(text[0]) + text[1..] + (text[^1] is '.' or '!' or '?' ? "" : ".");

    /// For what was chosen while looking at this light program's state.
    internal static AmbientClient For(AmbientEndpoint at) => at == null ? Shared : new(() => at, bound: true);

    /// The light program there is now, or null.
    internal Task<AmbientEndpoint> WhoAsync() => Task.Run(find);

    /// effects: AMB-63, also what each light can show by itself, where Pathweft's engine has learnt it.
    internal async Task<AmbientState> StateAsync(bool effects = false)
    {
        var look = new JsonObject { ["command"] = "snapshot" };
        if (effects) look["effects"] = true;
        var (root, at) = await LookAsync(look).ConfigureAwait(false);
        return root == null ? null : await WithSignsAsync(AmbientState.Parse(root) with { At = at }).ConfigureAwait(false);
    }

    /// Updates the remembered LED facts for one program from a hardware answer it just gave.
    internal static void RememberSigns(AmbientEndpoint at, AmbientHardware hardware)
    {
        if (at == null || hardware == null) return;
        if (signCache.Count > 16 && !signCache.ContainsKey(at)) signCache.Clear();
        var cache = signCache.GetOrAdd(at, _ => new());
        foreach (var old in hardware.Lights.Concat(hardware.Others))
            if (old.Id is { Length: > 0 }) cache.Known[old.Id] = new AmbientLightLeds(old.Matrix, old.LedNames.Length, old.Kind);
        Volatile.Write(ref cache.RetryAfter, 0);
    }

    /// Older OpenRGB programs do not tell a light's kind in the snapshot; ask their hardware once per program and unseen light.
    internal static async Task<AmbientState> WithSignsAsync(AmbientState state)
    {
        if (state == null || state.Own || state.At == null) return state;
        if (signCache.Count > 16 && !signCache.ContainsKey(state.At)) signCache.Clear();
        var cache = signCache.GetOrAdd(state.At, _ => new());
        static bool Needs(AmbientState s, LightSignCache c) => Environment.TickCount64 >= Volatile.Read(ref c.RetryAfter)
            && s.Levels.Lights.Any(l => l.Online && l.Kind is not { Length: > 0 } && !c.Known.ContainsKey(l.Id));
        if (Needs(state, cache))
        {
            await cache.Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (Needs(state, cache))
                {
                    string[] missing = [.. state.Levels.Lights.Where(l => l.Online && l.Kind is not { Length: > 0 } && !cache.Known.ContainsKey(l.Id)).Select(l => l.Id)];
                    try
                    {
                        _ = await For(state.At).HardwareAsync().ConfigureAwait(false);
                        foreach (string id in missing) cache.Known.TryAdd(id, null);
                    }
                    catch (InvalidOperationException)
                    {
                        Volatile.Write(ref cache.RetryAfter, Environment.TickCount64 + (long)SignRetryWait.TotalMilliseconds);
                    }
                }
            }
            finally { cache.Gate.Release(); }
        }
        var levels = ApplySigns(state.Levels, state.At);
        return ReferenceEquals(levels, state.Levels) ? state : state with { Levels = levels };
    }

    internal static AmbientLevels ApplySigns(AmbientLevels levels, AmbientEndpoint at)
    {
        if (levels == null || at == null || !signCache.TryGetValue(at, out var cache) || cache.Known.IsEmpty) return levels;
        bool changed = false;
        var lights = new AmbientLight[levels.Lights.Length];
        for (int i = 0; i < levels.Lights.Length; i++)
        {
            var light = levels.Lights[i];
            if (light.Leds == null && cache.Known.TryGetValue(light.Id, out var leds) && leds != null) { light = light with { Leds = leds }; changed = true; }
            lights[i] = light;
        }
        return changed ? levels with { Lights = lights } : levels;
    }

    /// The answer, and the light program that gave it.
    internal async Task<(JsonNode Root, AmbientEndpoint At)> LookAsync(JsonObject request)
    {
        var at = await Task.Run(find).ConfigureAwait(false);
        if (at == null) { Running = false; return default; }
        return (await AskAsync(request, at).ConfigureAwait(false), at);
    }

    /// device null: all lights.
    internal async Task<AmbientLevels> LevelAsync(string device, int level)
    {
        var request = new JsonObject { ["command"] = "intensity", ["target"] = device == null ? "master" : "device", ["value"] = level };
        if (device != null) request["device"] = device;
        var (root, at) = await LookAsync(request).ConfigureAwait(false);
        return root == null ? null : ApplySigns(AmbientLevels.Parse(root), at);
    }

    /// level null: the light follows the screen at night.
    internal Task NightLevelAsync(string device, int? level)
        => AskAsync(new() { ["command"] = "intensity", ["target"] = "night", ["device"] = device, ["value"] = level is { } n ? JsonValue.Create(n) : null });

    /// what: "lighting" or "screen"; mode: enable, forever, sunrise or duration.
    internal Task PauseAsync(string what, string mode, int minutes = 0)
    {
        var request = new JsonObject { ["command"] = "screen", ["action"] = "pause", ["target"] = what, ["mode"] = mode };
        if (mode == "duration") request["minutes"] = minutes;
        return AskAsync(request);
    }

    internal Task ScreenAsync(string action) => AskAsync(new() { ["command"] = "screen", ["action"] = action });
    internal Task ManageScreenAsync(bool on) => AskAsync(new() { ["command"] = "screen", ["action"] = "managed", ["enabled"] = on });
    internal Task OffsetAsync(string name, double delta) => AskAsync(new() { ["command"] = "screen", ["action"] = "offset", ["name"] = name, ["delta"] = delta });

    internal Task AwakeAsync(string mode, long seconds = 0, long until = 0)
    {
        var request = new JsonObject { ["command"] = "awake", ["action"] = "mode", ["mode"] = mode };
        if (mode == "interval") request["seconds"] = seconds;
        if (mode == "expiration") request["until_ms"] = until;
        return AskAsync(request);
    }

    internal Task KeepDisplayAsync(bool on) => AskAsync(new() { ["command"] = "awake", ["action"] = "display", ["enabled"] = on });

    /// AMB-07: one key of the output settings; the rest, the light map included, goes back exactly as it was just read.
    internal Task SaveOutputAsync(string key, JsonNode value) => SaveOutputAsync(settings => settings[key] = value?.DeepClone());

    internal Task SaveOutputAsync(Action<JsonObject> change) => SaveAsync(state =>
    {
        var settings = (JsonObject)state.Settings.DeepClone();
        change(settings);
        return new() { ["command"] = "save", ["revision"] = state.Revision, ["settings"] = settings, ["layout"] = state.Layout.DeepClone() };
    });

    internal Task SaveScreenAsync(Action<JsonObject> change) => SaveAsync(state =>
    {
        var settings = (JsonObject)state.Screen.Settings.DeepClone();
        change(settings);
        return new() { ["command"] = "screen", ["action"] = "save", ["revision"] = state.Screen.Revision, ["settings"] = settings };
    });

    /// AMB-26: the light map a page has edited, begun on the map `from`. The settings go back as they are now; a map that was
    /// changed elsewhere since then is not overwritten. The answer is the state with the saved map.
    internal Task<JsonNode> SaveMapAsync(JsonNode from, JsonArray layout) => SaveWithAsync(async state =>
    {
        if (!JsonNode.DeepEquals(state.Layout, from)) throw new InvalidOperationException("The light map was changed elsewhere. Discard your changes to see it.");
        await AmbientOwner.TakeAsync(state, layout.Where(l => l.Yes("enabled", true)).Select(l => l.Text("id")).Where(id => !state.Follows(id))).ConfigureAwait(false);
        return new() { ["command"] = "save", ["revision"] = state.Revision, ["settings"] = state.Settings.DeepClone(), ["layout"] = layout.DeepClone() };
    }, needed: true);

    /// AMB-22: whether a light follows the screen. Pathweft's own effect on it lets go before it does.
    internal Task EnableLightAsync(string device, bool on) => SaveWithAsync(async state =>
    {
        var layout = state.Layout.DeepClone();
        if ((layout as JsonArray)?.FirstOrDefault(l => l.Text("id") == device) is not JsonObject light) throw new InvalidOperationException("This light is not in the light map.");
        if (on) await AmbientOwner.TakeAsync(state, [device]).ConfigureAwait(false);
        light["enabled"] = on;
        return new() { ["command"] = "save", ["revision"] = state.Revision, ["settings"] = state.Settings.DeepClone(), ["layout"] = layout };
    }, needed: true);

    /// Pathweft's own effect takes a light that does not follow the screen: an effect chosen for it here is forgotten.
    internal Task LetGoAsync(string device) => AskAsync(new() { ["command"] = "hardware", ["action"] = "let_go", ["device"] = device });

    /// What a light can show by itself. Asked again and again, it stays open for that; an effect is shown at once.
    internal async Task<AmbientEffects> EffectsAsync(string device, JsonObject effect = null, string identity = null)
    {
        var request = new JsonObject { ["command"] = "hardware", ["device"] = device };
        if (effect != null) request["effect"] = effect;
        if (effect != null && identity != null) request["identity"] = identity;
        return await AskAsync(request).ConfigureAwait(false) is { } root ? AmbientEffects.Parse(root) : throw new InvalidOperationException(NotAnswering);
    }

    internal async Task<AmbientFound[]> FindLightsAsync()
        => await AskAsync(new() { ["command"] = "network", ["action"] = "find" }).ConfigureAwait(false) is { } root ? AmbientFound.Parse(root) : throw new InvalidOperationException(NotAnswering);

    /// again: the light of the settings that is paired anew, and keeps its place in the light map.
    internal Task AddLightAsync(string kind, string address, int sections, string again = null)
    {
        var request = new JsonObject { ["command"] = "network", ["action"] = "add", ["kind"] = kind, ["address"] = address };
        if (sections > 0) request["sections"] = sections;
        if (again != null) request["device"] = again;
        return AskAsync(request);
    }

    /// A light of the settings that waits to be paired on this PC, at the address it has by now.
    internal async Task PairLightAsync(string id)
    {
        var state = await StateAsync().ConfigureAwait(false) ?? throw new InvalidOperationException(NotAnswering);
        var light = state.Unpaired.FirstOrDefault(l => l.Id == id).Light ?? throw new InvalidOperationException("This light does not have to be paired any more.");
        AmbientFound there = null;
        try { there = (await FindLightsAsync().ConfigureAwait(false)).FirstOrDefault(f => f.Again == id); }
        catch (InvalidOperationException) { } // it is asked at the address it had; the engine refuses another light there
        await AddLightAsync(light.Kind, there?.Address ?? light.Address, light.Sections, id).ConfigureAwait(false);
    }

    internal Task RemoveLightAsync(string id) => AskAsync(new() { ["command"] = "network", ["action"] = "remove", ["device"] = id });

    internal Task IntervalsAsync(IEnumerable<AmbientInterval> all) => AskAsync(new()
    {
        ["command"] = "awake", ["action"] = "intervals", ["intervals"] = new JsonArray([.. all.Select(i => (JsonNode)new JsonObject { ["label"] = i.Label, ["seconds"] = i.Seconds })]),
    });

    /// AMB-28: device null: all lights, for two seconds. AMB-22: not those that Pathweft's own effects have.
    internal async Task IdentifyAsync(string device)
    {
        await AmbientTest.IdentifyAsync(this, device == null ? new() { ["command"] = "identify_all" } : new() { ["command"] = "identify", ["device"] = device }).ConfigureAwait(false);
    }

    /// AMB-22: a test reaches every light of the map, if only to darken it. The request names those that Pathweft's own effects have.
    internal async Task PrepareTestAsync(JsonObject request)
    {
        if (await StateAsync().ConfigureAwait(false) is not { Own: true } state) return;
        if (request.Text("command") is "calibrate" or "preview_standby") request["numbered"] = true; // kept by its number, not by the connection
        string one = request.Text("device");
        if (one != null && (await AmbientOwner.TakenAsync(state, [one]).ConfigureAwait(false)).Length > 0) throw new InvalidOperationException("Pathweft's own effect has this light.");
        string[] taken;
        try { taken = await AmbientOwner.TakenAsync(state, state.Devices.Select(d => d.Id)).ConfigureAwait(false); }
        catch (InvalidOperationException) { taken = [.. state.Devices.Where(d => d.Vendor != 0 && d.Id != one && !state.Follows(d.Id)).Select(d => d.Id)]; } // not known, so none that it may have
        request["except"] = new JsonArray([.. taken.Select(id => (JsonNode)id)]);
    }

    /// Whichever test it is, also another view's.
    internal Task StopTestAsync()
    {
        AmbientTest.EndPresent();
        return AskAsync(new() { ["command"] = "stop_test" });
    }

    /// AMB-37: the capture and the lights are looked for anew.
    internal Task RecoverAsync() => AskAsync(new() { ["command"] = "recover" });

    Task SaveAsync(Func<AmbientState, JsonObject> make, bool needed = false) => SaveWithAsync(state => Task.FromResult(make(state)), needed);

    /// Read, changed and written with one and the same light program. Null: none runs, and it was not needed.
    async Task<JsonNode> SaveWithAsync(Func<AmbientState, Task<JsonObject>> make, bool needed)
    {
        await saving.WaitAsync().ConfigureAwait(false);
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                if (await StateAsync().ConfigureAwait(false) is not { } state)
                {
                    if (needed) throw new InvalidOperationException(NotAnswering); // the draft must not look saved
                    return null;
                }
                try { return await AskAsync(await make(state).ConfigureAwait(false), state.At).ConfigureAwait(false) ?? throw new InvalidOperationException(NotAnswering); }
                catch (InvalidOperationException error) when (attempt == 0 && error.Message.Contains("changed in another", StringComparison.OrdinalIgnoreCase)) { }
            }
        }
        finally { saving.Release(); }
    }

    static AmbientEndpoint FindRunning()
    {
        if (Settings.Profile != null) return null; // a test copy never touches the real lights
        return AmbientEngine.Find() ?? FindOpenRgb()?.At;
    }

    /// The OpenRGB light program in this session: how to talk to it, its settings folder and its program's.
    internal static (AmbientEndpoint At, string Folder, string Program)? FindOpenRgb()
    {
        int session = Process.GetCurrentProcess().SessionId;
        foreach (var process in Process.GetProcessesByName("OpenRGB"))
            using (process)
            {
                try
                {
                    if (process.SessionId != session || RunningApps.ImagePath(process.Id) is not { } image) continue;
                    string program = Path.GetDirectoryName(image);
                    if (FindRecord(program, process.Id, out string folder) is { } found) return (found, folder, program);
                }
                catch (InvalidOperationException) { } // ended meanwhile
            }
        return null;
    }

    /// The record of this process: in the program's folder, a folder beside it (its state folder), or OpenRGB's own settings folder.
    internal static AmbientEndpoint FindRecord(string programFolder, int pid) => FindRecord(programFolder, pid, out _);

    /// Where that record can be.
    internal static IEnumerable<string> RecordFiles(string programFolder)
    {
        const string name = "office-control.json";
        yield return Path.Combine(programFolder, name);
        if (Settings.Profile == null) yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenRGB", name);
        if (Path.GetDirectoryName(programFolder) is not { } beside) yield break;
        foreach (string folder in Directory.EnumerateDirectories(beside).Take(200)) yield return Path.Combine(folder, name);
    }

    static AmbientEndpoint FindRecord(string programFolder, int pid, out string settings)
    {
        settings = null;
        try
        {
            foreach (string file in RecordFiles(programFolder))
                if (ReadRecord(file, "OpenRGBOffice-") is { } record && record.Pid == pid) { settings = Path.GetDirectoryName(file); return record; }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// kind: how the names of its pipes begin.
    internal static AmbientEndpoint ReadRecord(string file, string kind)
    {
        try
        {
            if (new FileInfo(file) is not { Exists: true, Length: < 4096 }) return null;
            var record = JsonNode.Parse(File.ReadAllText(file));
            string pipe = record.Text("endpoint"), token = record.Text("token");
            long pid = record.Whole("pid", 0);
            return pid is > 0 and <= int.MaxValue && record.Whole("protocol", 0) == 1 && token is { Length: > 0 }
                && pipe != null && pipe.StartsWith($"{kind}{pid}-", StringComparison.Ordinal) ? new(pipe, token, (int)pid) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
