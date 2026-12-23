#if DEBUG
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FileExplorer.Macros;

namespace FileExplorer.Automations;

// KEY-02 (docs/TOOLKIT.md): verification for numpad macros (store, recorder, player, extended keys, scan codes,
// horizontal wheel, multi-monitor virtual desktop coordinates, held key release on stop, and macro.play step).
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
            MacroPlayer.SendForVerification = sent.Add;
            MacroPlayer.VirtualDesktopForVerification = (-1920, 0, 3840, 1080);

            // Recorder: key down/up, held key auto-released on Stop, mouse move + hwheel, Esc stops
            using var rec = new MacroRecorder();
            rec.Start(clicks: true, movement: true, useRealHooks: false);
            rec.RecordKey(0x27, 0x4D, extended: true, down: true, delayMs: 0); // Right arrow (extended), left held
            rec.RecordMouse(MacroEventKind.MouseMove, x: -960, y: 540, delayMs: 10);
            rec.RecordMouse(MacroEventKind.MouseHWheel, delta: 120, delayMs: 5);
            var recorded = rec.Stop();
            check(recorded.Length == 4 && recorded[^1].Kind == MacroEventKind.KeyUp && recorded[^1].Key == 0x27 && recorded[^1].Extended,
                "KEY-02 recorder releases held keys on Stop and preserves extended/scan flags");

            // Store round-trip and damaged backup
            var seq = new MacroSequence(1, recorded, Repeat: 1, IgnoreDelays: true, BreakOnKey: true);
            MacroStore.Write(new MacroData(true, [seq]));
            var back = MacroStore.Read(out string damaged);
            check(damaged == null && back.On && back.Sequences.Length == 1 && back.Sequences[0].Steps.Length == 4, "KEY-02 MacroStore round-trip");

            // Player: extended key, scan code, virtual desktop coords, horizontal wheel
            sent.Clear();
            MacroPlayer.PlaySync(seq);
            check(sent.Any(s => s.Contains("vk=0x27") && s.Contains("scan=0x4D") && s.Contains("ext=1")), "KEY-02 player sends extended key and scan code");
            check(sent.Any(s => s.Contains("hwheel delta=120")), "KEY-02 player plays horizontal wheel");
            var (nx, ny) = MacroPlayer.NormalizeVirtualDesktop(-960, 540);
            check(nx > 16000 && nx < 17000 && ny > 32000 && ny < 33500, $"KEY-02 virtual desktop normalization ({nx},{ny})");

            // Player: cancelling while a key is held releases it
            sent.Clear();
            var heldSeq = new MacroSequence(2, [new(MacroEventKind.KeyDown, 0, Key: 0x41, ScanCode: 0x1E), new(MacroEventKind.KeyUp, 5000, Key: 0x41, ScanCode: 0x1E)], Repeat: 1, IgnoreDelays: false);
            using var cts = new CancellationTokenSource(50);
            MacroPlayer.PlaySync(heldSeq, cts);
            check(sent.Count == 2 && sent[0].StartsWith("key down vk=0x41") && sent[1].StartsWith("key up vk=0x41"), "KEY-02 stopping mid-macro releases held keys");

            // Automation step macro.play
            var stepCalls = new List<string>();
            AutomationSteps.CallsForVerification = stepCalls;
            var playKind = AutomationSteps.Of("macro.play");
            check(playKind != null, "KEY-02 macro.play automation step is registered");
            string err = await playKind.RunAsync(new AutomationPart("macro.play", new() { ["digit"] = "3" }), new(AutomationItem.New("t"), "test", _ => { }, (_, _) => Task.FromResult<string>(null)), CancellationToken.None);
            check(err == null && stepCalls.Contains("macro.play 3"), "KEY-02 macro.play step runs through fake");

            // Damaged macros.json backup
            File.WriteAllText(MacroStore.FilePath, "{ broken");
            var empty = MacroStore.Read(out damaged);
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
