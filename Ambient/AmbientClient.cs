// AMB-01, AMB-07 (docs/AMBIENT.md): the light program is OpenRGB with the OpenRGB-Ambient plugin (OfficeControlServer.h, protocol 1).
// It publishes a pipe and a token in office-control.json beside its folder; one JSON object a line, answered with
// {"id","ok","result"} or {"id","ok":false,"error"}.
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

internal sealed class AmbientClient(Func<AmbientEndpoint> find)
{
    const int MaxAnswer = 8 * 1024 * 1024;
    internal const string NotAnswering = "The light program does not answer.";
    internal static AmbientClient Shared { get; private set; } = new(FindRunning);
    internal static TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2), ReplyTimeout = TimeSpan.FromSeconds(10);

    readonly SemaphoreSlim saving = new(1, 1);
    long next;

    /// Whether the last request found the light program.
    internal bool Running { get; private set; }

#if DEBUG
    internal static void UseForVerification(Func<AmbientEndpoint> endpoint) => Shared = new(endpoint ?? FindRunning);
#endif

    /// The answer's result, or null when the light program is not running. A refusal, or an answer that did not come, throws
    /// InvalidOperationException with words for the user.
    internal async Task<JsonNode> AskAsync(JsonObject request)
    {
        var at = await Task.Run(find).ConfigureAwait(false);
        Running = at != null;
        if (at == null) return null;
        long id = Interlocked.Increment(ref next);
        request["id"] = id;
        request["token"] = at.Token;
        bool sent = false;
        try
        {
            using var pipe = new NamedPipeClientStream(".", at.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync((int)ConnectTimeout.TotalMilliseconds).ConfigureAwait(false);
            if (!AdministratorSession.ServerPid(pipe, out uint owner) || owner != at.Pid) { Running = false; return null; }
            using var wait = new CancellationTokenSource(ReplyTimeout);
            var line = Encoding.UTF8.GetBytes(request.ToJsonString() + "\n");
            await pipe.WriteAsync(line, wait.Token).ConfigureAwait(false);
            sent = true;
            var answer = JsonNode.Parse(await ReadLineAsync(pipe, wait.Token).ConfigureAwait(false));
            if (answer.Whole("id", -1) != id) throw new IOException("another answer");
            if (!answer.Yes("ok")) throw new InvalidOperationException(answer.Text("error") is { Length: > 0 } why ? Sentence(why) : "The light program refused this.");
            return answer.At("result") ?? new JsonObject();
        }
        catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or JsonException)
        {
            throw new InvalidOperationException(error is UnauthorizedAccessException ? "Windows does not let Pathweft talk to the light program."
                : sent ? "The light program did not answer. It is not known whether the change was made." : NotAnswering, error);
        }
        finally { request.Remove("token"); }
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

    static string Sentence(string text) => char.ToUpperInvariant(text[0]) + text[1..] + (text[^1] is '.' or '!' or '?' ? "" : ".");

    internal async Task<AmbientState> StateAsync()
        => await AskAsync(new() { ["command"] = "snapshot" }).ConfigureAwait(false) is { } root ? AmbientState.Parse(root) : null;

    /// device null: all lights.
    internal async Task<AmbientLevels> LevelAsync(string device, int level)
    {
        var request = new JsonObject { ["command"] = "intensity", ["target"] = device == null ? "master" : "device", ["value"] = level };
        if (device != null) request["device"] = device;
        return await AskAsync(request).ConfigureAwait(false) is { } root ? AmbientLevels.Parse(root) : null;
    }

    internal Task FullscreenLevelAsync(int level) => AskAsync(new() { ["command"] = "intensity", ["target"] = "fullscreen", ["value"] = level });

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
    internal Task SaveOutputAsync(string key, JsonNode value) => SaveAsync(state =>
    {
        var settings = (JsonObject)state.Settings.DeepClone();
        settings[key] = value?.DeepClone();
        return new() { ["command"] = "save", ["revision"] = state.Revision, ["settings"] = settings, ["layout"] = state.Layout.DeepClone() };
    });

    internal Task SaveScreenAsync(Action<JsonObject> change) => SaveAsync(state =>
    {
        var settings = (JsonObject)state.Screen.Settings.DeepClone();
        change(settings);
        return new() { ["command"] = "screen", ["action"] = "save", ["revision"] = state.Screen.Revision, ["settings"] = settings };
    });

    async Task SaveAsync(Func<AmbientState, JsonObject> make)
    {
        await saving.WaitAsync().ConfigureAwait(false);
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                if (await StateAsync().ConfigureAwait(false) is not { } state) return;
                try { await AskAsync(make(state)).ConfigureAwait(false); return; }
                catch (InvalidOperationException error) when (attempt == 0 && error.Message.Contains("changed in another", StringComparison.OrdinalIgnoreCase)) { }
            }
        }
        finally { saving.Release(); }
    }

    static AmbientEndpoint FindRunning()
    {
        if (Settings.Profile != null) return null; // a test copy never touches the real lights
        int session = Process.GetCurrentProcess().SessionId;
        foreach (var process in Process.GetProcessesByName("OpenRGB"))
            using (process)
            {
                try
                {
                    if (process.SessionId != session || Packages.RunningApps.ImagePath(process.Id) is not { } image) continue;
                    if (FindRecord(Path.GetDirectoryName(image), process.Id) is { } found) return found;
                }
                catch (InvalidOperationException) { } // ended meanwhile
            }
        return null;
    }

    /// The record of this process: in the program's folder, a folder beside it (its state folder), or OpenRGB's own settings folder.
    internal static AmbientEndpoint FindRecord(string programFolder, int pid)
    {
        IEnumerable<string> Places()
        {
            yield return programFolder;
            if (Settings.Profile == null) yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenRGB");
            if (Path.GetDirectoryName(programFolder) is not { } beside) yield break;
            foreach (string folder in Directory.EnumerateDirectories(beside).Take(200)) yield return folder;
        }
        try { return Places().Select(folder => ReadRecord(Path.Combine(folder, "office-control.json"), pid)).FirstOrDefault(r => r != null); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    static AmbientEndpoint ReadRecord(string file, int pid)
    {
        try
        {
            if (new FileInfo(file) is not { Exists: true, Length: < 4096 }) return null;
            var record = JsonNode.Parse(File.ReadAllText(file));
            string pipe = record.Text("endpoint"), token = record.Text("token");
            return record.Whole("pid", 0) == pid && record.Whole("protocol", 0) == 1 && token is { Length: > 0 }
                && pipe != null && pipe.StartsWith($"OpenRGBOffice-{pid}-", StringComparison.Ordinal) ? new(pipe, token, pid) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
