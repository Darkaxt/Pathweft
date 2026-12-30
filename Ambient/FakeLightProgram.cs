#if DEBUG
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace FileExplorer.Ambient;

/// The checks' own light program: the pipe, the token and the answers of OpenRGB-Ambient's OfficeControlServer.h with made-up
/// lights. It drives nothing.
internal sealed partial class FakeLightProgram : IDisposable
{
    readonly CancellationTokenSource stop = new();
    readonly string token = Guid.NewGuid().ToString("N");
    readonly string pipe = $"OpenRGBOffice-{Environment.ProcessId}-{Guid.NewGuid():N}";
    readonly object gate = new();
    internal readonly JsonObject State;
    /// Every request but the snapshots, without its token and number.
    internal readonly ConcurrentQueue<string> Requests = new();
    internal int Snapshots, Strangers;
    /// How often the picture of the screen was asked for.
    internal int Pictures;
    /// Who is connected now; a test of the OpenRGB light program ends when the one who asked for it hangs up.
    internal int Connected;
    /// Refuses the next change with this text.
    internal string Refuse;
    /// It says yes and changes nothing.
    internal bool Forgets;
    /// Takes the next change and never answers it.
    internal bool Silent;
    /// Runs between a snapshot and the change after it: another panel's change.
    internal Action<JsonObject> Meanwhile;
    internal int AnswerDelay;
    /// Answers that are ready wait for this: what is changed meanwhile is not in them.
    internal volatile TaskCompletionSource Hold;
    internal volatile bool Holding;
    /// The number of the last test the own engine began, how often it was kept, and which connection the OpenRGB program's test hangs on.
    internal int Test, Kept;
    NamedPipeServerStream tester;

    internal AmbientEndpoint Endpoint => stop.IsCancellationRequested ? null : new(pipe, token, Environment.ProcessId);
    /// The record by which another process finds this one, in a folder of the checks.
    internal void Tell(string folder)
    {
        System.IO.Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "office-control.json"), new JsonObject { ["endpoint"] = pipe, ["token"] = token, ["pid"] = Environment.ProcessId, ["protocol"] = 1 }.ToJsonString());
    }
    internal string[] Take() { var all = Requests.ToArray(); Requests.Clear(); return all; }
    internal void Change(Action<JsonObject> change) { lock (gate) change(State); }
    internal JsonNode Read(Func<JsonObject, JsonNode> read) { lock (gate) return read(State)?.DeepClone(); }

    internal FakeLightProgram(int lights = 3)
    {
        State = (JsonObject)JsonNode.Parse("""
            {"revision":7,"online":["l1"],
             "settings":{"monitor":"primary","enabled":true,"fps":15,"smoothing_ms":140,"strategy":"mapped","black_bar_detect":true,"saturation":1.2,"brightness":1,
               "follow_display_brightness":true,"standby":"hold","fullscreen_intensity":60,"fullscreen_profiles":{"C:/Films/player.exe":40},"a_later_setting":{"x":[1,2.5]}},
             "layout":[{"id":"l1","x":0.125,"y":0.5}],
             "intensity":{"revision":3,"master":80,"fullscreen":60,"night_weight":0,"devices":[]},
             "status":{"awake":{"mode":"automatic","keep_screen_on":false,"until_ms":0,"interval_seconds":0,"active":false,"error":"",
               "intervals":[{"label":"30 minutes","seconds":1800},{"label":"2 hours","seconds":7200}]}},
             "screen":{"managed":true,"screen_disabled":false,"lighting_disabled":false,"screen_pause":{"kind":"none","until":0},"lighting_pause":{"kind":"none","until":0},
               "automatic_pause":"","temperature":5200,"brightness":0.95,"temperature_offset":0,"brightness_offset":0,"preview":false,"error":"","cycle_seconds":43200,"cycle_state":"day","revision":11,"sunrise":"07:20","sunset":"16:30",
               "settings":{"DayConfiguration":{"Temperature":6600,"Brightness":1},"NightConfiguration":{"Temperature":3900,"Brightness":0.85},"ConfigurationTransitionDuration":"00:40:00",
                 "ConfigurationTransitionOffset":0,"ConfigurationSmoothingMaxDuration":"00:00:05","IsManualSunriseSunsetEnabled":true,"ManualSunriseTime":"07:20:00","ManualSunsetTime":"16:30:00",
                 "Location":null,"IsDefaultToDayConfigurationEnabled":false,"IsConfigurationSmoothingEnabled":true,"IsPauseWhenFullScreenEnabled":false,"IsGammaPollingEnabled":false,
                 "IsApplicationWhitelistEnabled":true,"WhitelistedApplications":[{"ExecutableFilePath":"C:/Films/player.exe"}],"ToggleHotKey":{"Key":20,"Modifiers":3}}}}
            """);
        SetLights(lights);
        _ = Task.Run(AcceptAsync);
    }

    /// The second light is not connected.
    internal void SetLights(int count) => Change(s => s["intensity"]["devices"] = new JsonArray(Enumerable.Range(1, count).Select(i => (JsonNode)new JsonObject
    {
        ["id"] = "l" + i, ["name"] = i switch { 1 => "Desk lamp", 2 => "Shelf strip", 3 => "Keyboard", _ => "Light " + i }, ["online"] = i != 2, ["value"] = 100 - i * 10 % 100, ["night"] = i == 1 ? 25 : null,
    }).ToArray()));

    async Task AcceptAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 16, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try { await server.WaitForConnectionAsync(stop.Token); }
            catch (Exception error) when (error is OperationCanceledException or IOException) { server.Dispose(); continue; }
            _ = Task.Run(() => ServeAsync(server));
        }
    }

    async Task ServeAsync(NamedPipeServerStream server)
    {
        Interlocked.Increment(ref Connected);
        using (server)
            try
            {
                using var reader = new StreamReader(server, new UTF8Encoding(false), false, 4096, true);
                while (await reader.ReadLineAsync(stop.Token) is { } line)
                {
                    var request = (JsonObject)JsonNode.Parse(line);
                    if (request.Text("token") != token) { Interlocked.Increment(ref Strangers); return; }
                    if (AnswerDelay > 0) await Task.Delay(AnswerDelay, stop.Token);
                    if (Answer(request, server) is not { } answer) { await Task.Delay(Timeout.Infinite, stop.Token); return; }
                    var bytes = Encoding.UTF8.GetBytes(answer.ToJsonString() + "\n");
                    if (Hold is { } hold) { Holding = true; await hold.Task.WaitAsync(stop.Token); }
                    // in two parts, as a long answer arrives
                    await server.WriteAsync(bytes.AsMemory(0, bytes.Length / 2), stop.Token);
                    await server.FlushAsync(stop.Token);
                    await server.WriteAsync(bytes.AsMemory(bytes.Length / 2), stop.Token);
                }
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
            finally
            {
                lock (gate) if (tester == server) (tester, State["test_mode"]) = (null, "none");
                Interlocked.Decrement(ref Connected);
            }
    }

    JsonObject Answer(JsonObject request, NamedPipeServerStream from)
    {
        long id = request.Whole("id", 0);
        JsonObject Good(JsonNode result) => new() { ["id"] = id, ["ok"] = true, ["result"] = result?.DeepClone() ?? new JsonObject() };
        JsonObject Bad(string why) => new() { ["id"] = id, ["ok"] = false, ["error"] = why };
        lock (gate)
        {
            string command = request.Text("command");
            if (command == "snapshot")
            {
                Snapshots++;
                if (request.Yes("preview")) Pictures++;
                if (request.Yes("hardware") && RefuseHardware is { } whyHw) { HardwareLooks++; RefuseHardware = null; return Bad(whyHw); }
                return Good(Snapshot(request));
            }
            if (command == "keep_test")
            {
                bool runs = State.Text("test_mode") != "none" && request.Whole("test", 0) == Test;
                if (runs) Kept++;
                return Good(new JsonObject { ["accepted"] = runs });
            }
            if (Meanwhile is { } other) { Meanwhile = null; other(State); }
            request.Remove("id"); request.Remove("token");
            Requests.Enqueue(request.ToJsonString());
            if (Refuse is { } why) { Refuse = null; return Bad(why); }
            if (Silent) { Silent = false; return null; }
            if (Forgets) return Good(null);
            if (AnswerOwn(command, request, from, Good, Bad) is { } own) return own;
            var screen = (JsonObject)State["screen"];
            var awake = (JsonObject)State["status"]["awake"];
            switch (command, request.Text("action") ?? request.Text("target"))
            {
                case ("identify" or "identify_all" or "recover", _): return Good(null);
                case ("calibrate" or "preview_standby" or "stop_test", _):
                    State["test_mode"] = command switch { "calibrate" => "calibration", "stop_test" => "none", _ => "standby" };
                    tester = command == "stop_test" ? null : from;
                    return Good(null);
                case ("intensity", "master"): State["intensity"]["master"] = request["value"].DeepClone(); return Good(State["intensity"]);
                case ("intensity", "fullscreen"): State["intensity"]["fullscreen"] = request["value"].DeepClone(); State["settings"]["fullscreen_intensity"] = request["value"].DeepClone(); return Good(State["intensity"]);
                case ("intensity", var what):
                    var light = (JsonObject)((JsonArray)State["intensity"]["devices"]).First(d => d.Text("id") == request.Text("device"));
                    light[what == "night" ? "night" : "value"] = request["value"]?.DeepClone();
                    return Good(State["intensity"]);
                case ("save", _):
                    if (request.Whole("revision", 0) != State.Whole("revision", 0)) return Bad("Settings changed in another panel. Reload before saving");
                    State["settings"] = request["settings"].DeepClone(); State["layout"] = request["layout"].DeepClone(); State["revision"] = State.Whole("revision", 0) + 1;
                    if (State["settings"].At("fullscreen_intensity") is { } full) State["intensity"]["fullscreen"] = full.DeepClone();
                    return Good(State);
                case ("screen", "save"):
                    if (request.Whole("revision", 0) != screen.Whole("revision", 0)) return Bad("Settings changed in another panel. Reload before saving");
                    screen["settings"] = request["settings"].DeepClone(); screen["revision"] = screen.Whole("revision", 0) + 1;
                    return Good(screen);
                case ("screen", "managed"): screen["managed"] = request["enabled"].DeepClone(); return Good(screen);
                case ("screen", "preview"): screen["preview"] = !screen.Yes("preview"); return Good(screen);
                case ("screen", "offset"): screen[request.Text("name")] = screen.Number(request.Text("name"), 0) + request.Number("delta", 0); return Good(screen);
                case ("screen", "offset_reset"): screen["temperature_offset"] = 0; screen["brightness_offset"] = 0; return Good(screen);
                case ("screen", "pause"):
                    string part = request.Text("target") == "lighting" ? "lighting" : "screen", mode = request.Text("mode");
                    screen[part + "_disabled"] = mode != "enable";
                    screen[part + "_pause"] = new JsonObject
                    {
                        ["kind"] = mode == "enable" ? "none" : mode,
                        ["until"] = mode == "duration" ? DateTimeOffset.Now.AddMinutes(request.Number("minutes", 0)).ToUnixTimeMilliseconds() : 0,
                    };
                    return Good(screen);
                case ("awake", "display"): awake["keep_screen_on"] = request["enabled"].DeepClone(); return Good(awake);
                case ("awake", "mode"):
                    awake["mode"] = request["mode"].DeepClone(); awake["interval_seconds"] = request.Whole("seconds", 0);
                    awake["until_ms"] = request.Text("mode") == "interval" ? DateTimeOffset.Now.AddSeconds(request.Number("seconds", 0)).ToUnixTimeMilliseconds() : request.Whole("until_ms", 0);
                    return Good(awake);
                default: return Bad("Unknown command");
            }
        }
    }

    public void Dispose() => stop.Cancel();
}
#endif
