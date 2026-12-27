#if DEBUG
using System.Diagnostics;
using System.IO;
using FileExplorer.Ambient;

namespace FileExplorer;

// AMB-10, AMB-11, AMB-35 (docs/AMBILIGHT.md): Pathweft's client and helper against the real engine in a process of its own, with
// pretended lights, displays and pictures: the engine's test program, native/pathweft-lights/src/life_tests.rs. It touches no light
// and no screen. The script passes it as -LightsEngine; without it these checks are left out and said to be.
public partial class MainWindow
{
    static async Task VerifyAmbientEngine(string root, Action<bool, string> check)
    {
        if (Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_LIGHTS_EXE") is not { Length: > 0 } exe)
        {
            Console.WriteLine("The light engine was not passed: its checks are left out.");
            return;
        }
        string folder = Path.Combine(root, "ambient", "engine-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var copy = new AmbientEngine.Copy(exe, folder, "-" + Path.GetFileName(folder), () =>
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "life::tests::child", "--exact" } };
            start.Environment["PATHWEFT_LIGHTS_CHILD"] = folder;
            return start;
        });
        int Pid() { using var process = AmbientEngine.Running(copy); return process?.Id ?? 0; }
        var client = new AmbientClient(() => AmbientEngine.Find(copy));
        try
        {
            check(await client.StateAsync() == null && !client.Running, "AMB-10 no engine, nothing is found");
            int pages = 0;
            var helper = new AmbientEngine(copy, () => Interlocked.Increment(ref pages));
            check(await AmbientUntil(() => Pid() != 0, 20_000), "AMB-10 the helper starts the engine, and its record leads to it");
            int first = Pid();
            AmbientState state = null;
            async Task<bool> Reads(Func<AmbientState, bool> so, int ms = 10_000) => await UntilTrue(async () => (state = await client.StateAsync()) != null && so(state), ms);
            check(await Reads(s => s.Levels.Lights.Length == 3 && s.Levels.Lights.All(l => l.Online && l.Level == 100 && l.Night == null)), "AMB-11 the present client reads the engine's lights");
            check(state is { Lit: true, Awake.Mode: "automatic", Awake.Intervals.Length: 3, Screen.Managed: false, Levels.All: 100, Levels.Fullscreen: 50 } && state.Screen.Settings.Count > 5 && state.Settings.Yes("enabled"),
                "AMB-11 and its levels, keep awake, warm screen and settings");

            string light = state.Levels.Lights[0].Id;
            await client.LevelAsync(null, 80);
            await client.LevelAsync(light, 40);
            await client.NightLevelAsync(light, 15);
            await client.SaveOutputAsync("fullscreen_intensity", 30);
            await client.SaveOutputAsync("standby", System.Text.Json.Nodes.JsonValue.Create("aurora"));
            await client.AwakeAsync("interval", 1800);
            await client.KeepDisplayAsync(true);
            await client.ManageScreenAsync(true);
            await client.OffsetAsync("brightness_offset", -0.1);
            await client.SaveScreenAsync(j => j["IsPauseWhenFullScreenEnabled"] = true);
            await client.PauseAsync("lighting", "duration", 60);
            bool Changed(AmbientState s) => s.Levels.All == 80 && s.Levels.Fullscreen == 30 && s.Levels.Lights[0] is { Level: 40, Night: 15 } && s.Settings.Text("standby") == "aurora"
                && s.Awake is { Mode: "interval", KeepDisplay: true, Seconds: 1800, Until: not null } && s.Screen is { Managed: true, Adjusted: true, Lights: { Active: true, Until: not null } }
                && s.Screen.Settings.Yes("IsPauseWhenFullScreenEnabled") && !s.Lit;
            check(await Reads(Changed), "AMB-11 every command of the present client does what it says");
            check(await AmbientError(() => client.LevelAsync("no-such-light", 5)) is { Length: > 0 } why && why != AmbientClient.NotAnswering, "AMB-11 a refusal comes back in words");

            check(state.Own && state.Devices.Length == 3 && state.Follows(light) && await Task.Run(() => AmbientEngine.HasKeyboard(client, copy)) == false, "AMB-22 the engine tells what its lights are, and that none of them is the laptop's keyboard");
            await client.EnableLightAsync(light, false);
            bool alone = await Reads(s => !s.Follows(light));
            var map = new AmbientMap();
            map.Load(await client.AskAsync(new() { ["command"] = "snapshot", ["preview"] = true }));
            map.Pick(0); map.Enable(0, -1, true); map.Place(new(0.25, 0.25, 0.75, 0.5));
            await client.SaveMapAsync(map.Base, map.Write());
            check(alone && await Reads(s => s.Follows(light) && new AmbientMap() is var again && again.Load(new System.Text.Json.Nodes.JsonObject { ["layout"] = s.Layout.DeepClone() }) && again.Box is { } box && Math.Abs(box.Left - 0.25) < 1e-6 && Math.Abs(box.Bottom - 0.5) < 1e-6),
                "AMB-26 a light is switched off and on, and its place in the map is taken");
            await client.IdentifyAsync(light); await client.IdentifyAsync(null);
            using (var test = new AmbientTest())
            {
                await test.ShowStandbyAsync(client); bool shows = await Reads(s => s.Testing == "standby");
                await Task.Delay(6500); // longer than the engine waits for one that is not kept
                bool kept = await Reads(s => s.Testing == "standby", 100);
                test.Dispose();
                check(shows && kept && await Reads(s => s.Testing != "standby"), $"AMB-28 AMB-29 lights are identified, and the standby effect is shown for as long as its page has it: {shows} {kept}");
            }
            await client.IntervalsAsync([new("5 minutes", 300), .. state.Awake.Intervals]);
            await client.SaveOutputAsync(o => o["fullscreen_profiles"] = new System.Text.Json.Nodes.JsonObject { ["player.exe"] = new System.Text.Json.Nodes.JsonObject { [light] = 40 } });
            await client.SaveScreenAsync(j => { j["FocusWindowHotKey"] = "Ctrl+Alt+L"; j["ToggleHotKey"] = null; });
            check(await Reads(s => s.Awake.Intervals.Length == 4 && s.Settings.At("fullscreen_profiles").At("player.exe").Number(light) == 40 && s.Screen.Settings.Text("FocusWindowHotKey") == "Ctrl+Alt+L"), "AMB-29 it takes the times, the levels in programs and the shortcuts as Settings writes them");
            check(AmbientSettings.ReadyMadeForVerification("Cinema") is { } cinema && await AmbientError(() => client.SaveOutputAsync(o => { foreach (var (key, value) in cinema.ToArray()) o[key] = value?.DeepClone(); })) == null && await Reads(s => s.Settings.Text("strategy") == "adaptive" && s.Settings.Number("scene_cut") == 80), "AMB-29 and the ready-made values");
            await client.SaveOutputAsync("standby", "aurora");

            using (var process = AmbientEngine.Running(copy)) process.Kill();
            check(await AmbientUntil(() => Pid() is > 0 and var now && now != first, 20_000), "AMB-10 after a crash the helper starts it again");
            check(await Reads(Changed), "AMB-11 and everything that was set is still so");
            first = Pid();

            // The lights are paused; the effect of the keyboard gets the picture nevertheless.
            byte[] colours = null;
            bool runs = false;
            check(await AmbientUntil(() => (colours = AmbientEngine.Grid(client, 4, 2, out runs, out _)) != null, 10_000) && runs && colours.Length == 24 && colours[..3].SequenceEqual(new byte[] { 90, 80, 70 }),
                "AMB-35 the engine gives the colours for Pathweft's own effect, also while its lights are dark");

            helper.Dispose(); // only the helper starts anew
            helper = new AmbientEngine(copy, () => Interlocked.Increment(ref pages));
            await Task.Delay(500);
            using (var pressed = System.Threading.EventWaitHandle.OpenExisting(copy.PageSignal)) pressed.Set();
            check(await AmbientUntil(() => Volatile.Read(ref pages) == 1), "AMB-29 the engine's shortcut for the page reaches the helper once");
            check(Pid() == first, "AMB-10 the next helper looks after the engine that runs");
            string Refused(int? session) { try { AmbientEngine.RefuseElsewhere(copy, session); return null; } catch (IOException error) { return error.Message; } }
            check(Refused(null) == null && Refused(-1)?.Contains("another Windows session") == true && Pid() == first, "AMB-10 an update is refused while the same program runs in another session, and that one is left running");
            check(AmbientEngine.IsActive(copy) && !AmbientEngine.IsElsewhere(copy), "AMB-10 the engine of this session is not taken for another one's");
            var clock = Stopwatch.StartNew();
            await Task.Run(() => AmbientEngine.End(copy));
            check(Pid() == 0 && clock.Elapsed < TimeSpan.FromSeconds(10) && !File.Exists(copy.Record), $"AMB-10 it ends in order when it is asked to ({clock.ElapsedMilliseconds} ms)");
            await Task.Delay(1500);
            check(Pid() == 0, "AMB-10 and is not started again then");
            helper.Dispose();
            AmbientEngine.Grid(client, 4, 2, out runs, out _, copy);
            check(!runs, "AMB-35 without the engine Pathweft looks at the screen itself");

            // The child takes this file for the OpenRGB light program.
            string rival = Path.Combine(copy.Folder, "rival"), log = Path.Combine(copy.Folder, "logs", "lights.jsonl");
            bool Waits()
            {
                using var open = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); // the engine goes on writing it
                return new StreamReader(open).ReadToEnd().Contains("engine_waits");
            }
            bool Runs() { bool there = Mutex.TryOpenExisting(copy.Single, out var single); single?.Dispose(); return there; }
            File.WriteAllText(rival, "");
            helper = new AmbientEngine(copy, () => { });
            bool waits = await AmbientUntil(Waits, 10_000) && AmbientEngine.Find(copy) == null;
            clock.Restart();
            await Task.Run(() => AmbientEngine.End(copy));
            helper.Dispose();
            check(waits && await AmbientUntil(() => !Runs(), 3000) && clock.Elapsed < TimeSpan.FromSeconds(8), $"AMB-32 an engine that waits for the OpenRGB light program answers nobody, and ends when it is asked to ({clock.ElapsedMilliseconds} ms)");
            File.Delete(rival);
            await VerifyAmbientEnd(copy, client, Pid, check);
            await VerifyAmbientHandOver(copy, client, check);
        }
        finally
        {
            File.Delete(Path.Combine(folder, "slow"));
            await Task.Run(() => AmbientEngine.End(copy));
        }
    }

    /// The child takes its time at the end while the file "slow" is there; its record is gone by then.
    static async Task VerifyAmbientEnd(AmbientEngine.Copy copy, AmbientClient client, Func<int> pid, Action<bool, string> check)
    {
        string slow = Path.Combine(copy.Folder, "slow");
        var turns = new AmbientEngineTurns(() => new(copy, () => { }), () => AmbientEngine.End(copy));
        _ = turns.Use(true);
        bool begun = await AmbientUntil(() => pid() != 0, 20_000);
        int first = pid();
        using var old = Process.GetProcessById(first);
        File.WriteAllText(slow, "");
        var off = turns.Use(false);
        bool leaving = await AmbientUntil(() => !File.Exists(copy.Record), 5000);
        byte[] picture = AmbientEngine.Grid(client, 4, 2, out bool runs, out bool? keyboard, copy);
        check(begun && leaving && picture == null && runs && keyboard == null && AmbientEngine.IsActive(copy), "AMB-35 while the engine ends and answers nobody, Pathweft does not look at the screen beside it");
        var on = turns.Use(true);
        await Task.Delay(500);
        bool waits = !off.IsCompleted && !on.IsCompleted && !old.HasExited;
        File.Delete(slow);
        bool again = await AmbientUntil(() => pid() is > 0 and var now && now != first, 20_000);
        int second = pid();
        await Task.Delay(1500);
        check(waits && again && old.HasExited && pid() == second && Process.GetProcessesByName(Path.GetFileNameWithoutExtension(copy.Exe)).Length == 1, "AMB-10 switched off and on at once, the engine ends and exactly one begins after it");

        await Task.Run(() => AmbientEngine.End(copy)); // as an update does
        await AmbientUntil(() => turns.Use(true) is { IsCompleted: true } && pid() != 0, 20_000);
        check(pid() is > 0 and var third && third != second, "AMB-10 an engine that an update has ended begins again when the setting is followed anew");

        File.WriteAllText(slow, "");
        var clock = Stopwatch.StartNew();
        turns.Leave();
        var end = Task.Run(() => AmbientEngine.End(copy, TimeSpan.FromSeconds(2)));
        await Task.Delay(1000);
        bool patient = !end.IsCompleted;
        await end;
        check(patient && clock.Elapsed > TimeSpan.FromSeconds(1.9) && !AmbientEngine.IsActive(copy) && Process.GetProcessesByName(Path.GetFileNameWithoutExtension(copy.Exe)).Length == 0, $"AMB-10 the end is reported only when nothing of the engine is left, also when it has to be stopped ({clock.ElapsedMilliseconds} ms)");
        File.Delete(slow);

        // held by something that is no engine and does not go
        using var held = new Mutex(false, copy.Single);
        Exception told = null;
        try { await Task.Run(() => AmbientEngine.End(copy, TimeSpan.FromMilliseconds(300))); }
        catch (IOException error) { told = error; }
        check(told != null, "AMB-10 an end that cannot be confirmed is told, and an update does not go on");
    }

    /// The child has a keyboard shared with Pathweft's own effects while the file "keyboard" is there.
    static async Task VerifyAmbientHandOver(AmbientEngine.Copy copy, AmbientClient client, Action<bool, string> check)
    {
        File.WriteAllText(Path.Combine(copy.Folder, "keyboard"), "");
        int asked = 0;
        bool free = false;
        using var helper = new AmbientEngine(copy, () => { }, _ => { Interlocked.Increment(ref asked); return Task.FromResult(Volatile.Read(ref free)); });
        async Task<bool> Online() => (await client.StateAsync())?.Levels.Lights.FirstOrDefault(l => l.Id == "keyboard") is { Online: true };
        bool claimed = await AmbientUntil(() => Volatile.Read(ref asked) >= 3, 20_000);
        bool early = await Online(), its = await Task.Run(() => AmbientEngine.HasKeyboard(client, copy)) == true;
        Volatile.Write(ref free, true);
        check(claimed && !early && its && await UntilTrue(Online, 10_000), "AMB-22 the engine opens the laptop's keyboard only after the helper has said that it is free, and asks until then");
        File.Delete(Path.Combine(copy.Folder, "keyboard"));
    }
}
#endif
