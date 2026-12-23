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
                await Task.Delay(250); // allow FileSystemWatcher to reload without calling Reload()

                // Injected key ignored by hook
                check(!MacroPlayer.OnHookKey(0x61, 0x10, down: true), "KEY-02 hook ignores injected key");

                // Real OnHookKey path: down starts macro & swallows, repeat swallowed without stopping, up swallowed
                lock (sent) sent.Clear();
                bool downSwallowed = MacroPlayer.OnHookKey(0x61, 0, down: true);
                bool repeatSwallowed = MacroPlayer.OnHookKey(0x61, 0, down: true);
                bool upSwallowed = MacroPlayer.OnHookKey(0x61, 0, down: false);
                await Task.Delay(80);
                bool stillPlaying = MacroPlayer.IsPlaying;
                // Second macro digit while BreakOnKey is false: swallowed and ignored
                bool secondSwallowed = MacroPlayer.OnHookKey(0x62, 0, down: true);
                MacroPlayer.OnHookKey(0x62, 0, down: false);
                check(downSwallowed && repeatSwallowed && upSwallowed && stillPlaying && secondSwallowed,
                    "KEY-02 OnHookKey swallows down/repeat/up without repeat-stopping and swallows second macro digit");

                // Session lock while playing stops macro and releases held key
                MacroPlayer.HandleSessionSwitch(SessionSwitchReason.SessionLock);
                await Task.Delay(120);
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
