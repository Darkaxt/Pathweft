#if DEBUG
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FileExplorer.Macros;
using Microsoft.Win32;

namespace FileExplorer.Automations;

// KEY-02 (docs/TOOLKIT.md): verification for numpad macros through real paths (OnHookKey down/repeat/up/injected/second digit,
// FileSystemWatcher reload from another writer, SessionSwitch lock release, recorder opening/injected filtering, and macro.play).
internal static partial class AutomationsVerification
{
    /// Waits for what a check needs, up to 5 s: a fixed pause is too short on a busy PC.
    static async Task Until(Func<bool> there)
    {
        for (int i = 0; i < 250 && !there(); i++) await Task.Delay(20);
    }

    internal static async Task CheckMacrosAsync(Action<bool, string> check)
    {
        var sent = new List<string>();
        var prevSend = MacroPlayer.SendForVerification;
        var prevVd = MacroPlayer.VirtualDesktopForVerification;
        var prevCalls = AutomationSteps.CallsForVerification;
        try
        {
            MacroPlayer.SendForVerification = s => { lock (sent) sent.Add(s); };
            MacroPlayer.VirtualDesktopForVerification = (-1920, 0, 3840, 1080);

            // Recorder: ignores opening key-up and injected events, releases held keys on Stop, preserves extended/scan flags
            using var rec = new MacroRecorder();
            rec.Start(clicks: true, movement: true, useRealHooks: false);
            rec.RecordKey(0x0D, 0x1C, extended: false, down: false, delayMs: 0); // opening Enter key-up ignored
            rec.RecordKey(0x42, 0x30, extended: false, down: true, delayMs: 0, flags: 0x10); // injected ignored
            rec.RecordKey(0x27, 0x4D, extended: true, down: true, delayMs: 0); // Right arrow (extended), left held
            rec.RecordMouse(MacroEventKind.MouseMove, x: -960, y: 540, delayMs: 10);
            rec.RecordMouse(MacroEventKind.MouseHWheel, delta: 120, delayMs: 5);
            var recorded = rec.Stop();
            check(recorded.Length == 4 && recorded[0].Key == 0x27 && recorded[^1].Kind == MacroEventKind.KeyUp && recorded[^1].Key == 0x27 && recorded[^1].Extended,
                "KEY-02 recorder ignores opening release/injected events, releases held keys on Stop, and preserves extended/scan flags");

            // Store round-trip + FileSystemWatcher pickup when written externally
            var slowSeq = new MacroSequence(1, [
                new(MacroEventKind.KeyDown, 0, Key: 0x41, ScanCode: 0x1E),
                new(MacroEventKind.KeyUp, 2000, Key: 0x41, ScanCode: 0x1E),
            ], Repeat: 1, IgnoreDelays: false, BreakOnKey: false);
            var otherSeq = new MacroSequence(2, recorded, Repeat: 1, IgnoreDelays: true, BreakOnKey: true);

            MacroPlayer.Start();
            try
            {
                MacroStore.Write(new MacroData(true, [slowSeq, otherSeq]));
                await Until(() => MacroPlayer.CachedForVerification is { On: true, Sequences.Length: 2 }); // the FileSystemWatcher's reload

                // Injected key ignored by hook
                check(!MacroPlayer.OnHookKey(0x61, 0x10, down: true), "KEY-02 hook ignores injected key");

                // Real OnHookKey path: down starts macro & swallows, repeat swallowed without stopping, up swallowed
                lock (sent) sent.Clear();
                bool downSwallowed = MacroPlayer.OnHookKey(0x61, 0, down: true);
                bool repeatSwallowed = MacroPlayer.OnHookKey(0x61, 0, down: true);
                bool upSwallowed = MacroPlayer.OnHookKey(0x61, 0, down: false);
                await Until(() => { lock (sent) return sent.Count == 1; });
                bool stillPlaying = MacroPlayer.IsPlaying;
                // Second macro digit while BreakOnKey is false: swallowed and ignored
                bool secondSwallowed = MacroPlayer.OnHookKey(0x62, 0, down: true);
                MacroPlayer.OnHookKey(0x62, 0, down: false);
                check(downSwallowed && repeatSwallowed && upSwallowed && stillPlaying && secondSwallowed,
                    "KEY-02 OnHookKey swallows down/repeat/up without repeat-stopping and swallows second macro digit: " + string.Join("/", downSwallowed, repeatSwallowed, upSwallowed, stillPlaying, secondSwallowed));

                // Session lock while playing stops macro and releases held key
                MacroPlayer.HandleSessionSwitch(SessionSwitchReason.SessionLock);
                await Until(() => { lock (sent) return sent.Any(s => s.StartsWith("key up vk=0x41")); });
                lock (sent)
                {
                    check(!MacroPlayer.IsPlaying && sent.Any(s => s.StartsWith("key down vk=0x41")) && sent.Any(s => s.StartsWith("key up vk=0x41")),
                        "KEY-02 session lock stops playing macro and releases held keys");
                }
            }
            finally { MacroPlayer.Stop(); }

            // PlayAsync unified path: extended key, scan code, virtual desktop coords, horizontal wheel
            lock (sent) sent.Clear();
            await MacroPlayer.PlayAsync(otherSeq);
            lock (sent)
            {
                check(sent.Any(s => s.Contains("vk=0x27") && s.Contains("scan=0x4D") && s.Contains("ext=1")), "KEY-02 player sends extended key and scan code");
                check(sent.Any(s => s.Contains("hwheel delta=120")), "KEY-02 player plays horizontal wheel");
            }
            var (nx, ny) = MacroPlayer.NormalizeVirtualDesktop(-960, 540);
            check(nx > 16000 && nx < 17000 && ny > 32000 && ny < 33500, $"KEY-02 virtual desktop normalization ({nx},{ny})");

            // An administrator's window in front: the macro ends, and its key is released once Windows passes input on again
            lock (sent) sent.Clear();
            MacroPlayer.Start();
            bool refused = false;
            MacroInput.RefusedForVerification = () => refused;
            var blocked = MacroPlayer.PlayAsync(new(3, [new(MacroEventKind.KeyDown, 0, Key: 0x41), new(MacroEventKind.KeyDown, 400, Key: 0x42), new(MacroEventKind.KeyUp, 0, Key: 0x41)]));
            await Until(() => { lock (sent) return sent.Count == 1; });
            refused = true;
            await Task.Delay(700);
            bool kept, held = !blocked.IsCompleted;
            lock (sent) kept = sent.Count == 1;
            refused = false;
            await blocked;
            lock (sent) check(held && kept && sent.Count == 2 && sent[1].StartsWith("key up vk=0x41"), "KEY-02 behind an administrator's window a macro sends nothing more, and its held key is released afterwards: " + string.Join(", ", sent));
            MacroInput.RefusedForVerification = null;

            // Passed on to the helper from another process: played there, waited for, stopped when the run is stopped
            lock (sent) sent.Clear();
            MacroStore.Write(new MacroData(true, [slowSeq, otherSeq]));
            check(await MacroRequests.PlayAsync(2, CancellationToken.None) is { } absent && absent.Contains("not running"), "KEY-02 Play a macro without the helper says so and plays nothing here");
            MacroRequests.Start();
            try
            {
                bool played = await MacroRequests.PlayAsync(2, CancellationToken.None) == null;
                lock (sent) check(played && sent.Any(s => s.Contains("hwheel delta=120")), "KEY-02 the helper plays the macro and the step ends with it");
                lock (sent) sent.Clear();
                using var ending = new CancellationTokenSource(1000);
                bool ended = false;
                try { await MacroRequests.PlayAsync(1, ending.Token); } catch (OperationCanceledException) { ended = true; }
                await Until(() => { lock (sent) return sent.Any(s => s.StartsWith("key up vk=0x41")); });
                lock (sent) check(ended && !MacroPlayer.IsPlaying && sent.Any(s => s.StartsWith("key up vk=0x41")), "KEY-02 a stopped run stops the macro in the helper and releases its key");
                MacroStore.Write(new MacroData(false, [slowSeq, otherSeq]));
                check(await MacroRequests.PlayAsync(2, CancellationToken.None) is { } off && off.Contains("Macros are off"), "KEY-02 no macro plays while the Macros switch is off");
            }
            finally { MacroRequests.Stop(); MacroPlayer.Stop(); }

            // Automation step macro.play
            var stepCalls = new List<string>();
            AutomationSteps.CallsForVerification = stepCalls;
            var playKind = AutomationSteps.Of("macro.play");
            check(playKind != null, "KEY-02 macro.play automation step is registered");
            string err = await playKind.RunAsync(new AutomationPart("macro.play", new() { ["digit"] = "3" }), new(AutomationItem.New("t"), "test", _ => { }, (_, _) => Task.FromResult<string>(null)), CancellationToken.None);
            check(err == null && stepCalls.Contains("macro.play 3"), "KEY-02 macro.play step runs through fake");

            // Damaged macros.json backup
            File.WriteAllText(MacroStore.FilePath, "{ broken");
            var empty = MacroStore.Read(out string damaged);
            check(!empty.On && empty.Sequences.Length == 0 && damaged != null && File.Exists(damaged), "KEY-02 damaged macros.json is backed up");
            MacroStore.Write(new MacroData(false, []));
        }
        finally
        {
            MacroPlayer.SendForVerification = prevSend;
            MacroPlayer.VirtualDesktopForVerification = prevVd;
            AutomationSteps.CallsForVerification = prevCalls;
        }
    }
}
#endif
