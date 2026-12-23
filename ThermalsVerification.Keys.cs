#if DEBUG
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FileExplorer.Automations;
using FileExplorer.Notices;
using FileExplorer.Thermals;
using Rectangle = System.Drawing.Rectangle;

namespace FileExplorer;

public partial class MainWindow
{
    internal async Task VerifyKeysAndNotices238Async(Action<bool, string> check)
    {
        // KEY-01: Special keys (store, switch off, single press, double press, double-only, unknown number, Lenovo Hotkeys running)
        var actions = new List<string>();
        var prevAction = SpecialKeys.ActionForVerification;
        var prevHotkeys = SpecialKeys.HotkeysRunningForVerification;
        try
        {
            SpecialKeys.ActionForVerification = actions.Add;
            SpecialKeys.HotkeysRunningForVerification = false;

            // Switch off: does nothing
            SpecialKeyStore.Write(new(false, [new(SpecialKeys.FnR, "", null)]));
            SpecialKeys.HandleKey(SpecialKeys.FnR);
            check(actions.Count == 0, "KEY-01 switch off does nothing");

            // Switch on, single press without double action: acts immediately
            SpecialKeyStore.Write(new(true, [
                new(SpecialKeys.FnR, "", null),
                new(SpecialKeys.FnF9, "automation:a1", "automation:a2"),
                new(SpecialKeys.FnN, "none", "automation:a3"),
                new(999, "automation:unknown", null),
            ]));
            SpecialKeys.HandleKey(SpecialKeys.FnR);
            check(actions.Count == 1 && actions[0] == $"{SpecialKeys.FnR}:single:default", "KEY-01 single press without double action acts at once");

            // Two presses within 500 ms: runs double action
            actions.Clear();
            SpecialKeys.HandleKey(SpecialKeys.FnF9);
            SpecialKeys.HandleKey(SpecialKeys.FnF9);
            check(actions.Count == 1 && actions[0] == $"{SpecialKeys.FnF9}:double:automation:a2", "KEY-01 two presses within 500 ms run double action");

            // Key with only a double-press action: single press after 500 ms does nothing, double press runs it
            actions.Clear();
            SpecialKeys.HandleKey(SpecialKeys.FnN);
            await Task.Delay(600);
            check(actions.Count == 0, "KEY-01 key with only a double-press action does nothing on single press");
            SpecialKeys.HandleKey(SpecialKeys.FnN);
            SpecialKeys.HandleKey(SpecialKeys.FnN);
            check(actions.Count == 1 && actions[0] == $"{SpecialKeys.FnN}:double:automation:a3", "KEY-01 key with only a double-press action runs on double press");

            // Unknown number
            actions.Clear();
            check(SpecialKeys.KeyName(999) == "Key #999", "KEY-01 unknown key number is named by its number");
            SpecialKeys.HandleKey(999);
            check(actions.Count == 1 && actions[0] == "999:single:automation:unknown", "KEY-01 unknown key number can trigger an automation");

            // Lenovo Hotkeys running: leaves keys alone
            actions.Clear();
            SpecialKeys.HotkeysRunningForVerification = true;
            SpecialKeys.HandleKey(SpecialKeys.FnR);
            check(actions.Count == 0, "KEY-01 leaves keys alone while Lenovo Hotkeys runs");

            // Damaged store backup
            File.WriteAllText(SpecialKeyStore.FilePath, "{ bad json");
            var recovered = SpecialKeyStore.Read(out string damaged);
            check(!recovered.On && recovered.Keys.Length == 0 && damaged != null && File.Exists(damaged), "KEY-01 damaged specialkeys.json is backed up");
            SpecialKeyStore.Write(new(false, []));
        }
        finally
        {
            SpecialKeys.ActionForVerification = prevAction;
            SpecialKeys.HotkeysRunningForVerification = prevHotkeys;
        }

        // KEY-03: Microphone and speakers quick controls tiles through fakes
        var prevCalls = AutomationSteps.CallsForVerification;
        var prevHasMic = AutomationSound.HasMicrophoneForVerification;
        var prevHasSpk = AutomationSound.HasSpeakersForVerification;
        var prevMicMuted = AutomationSound.MicrophoneMutedForVerification;
        var prevSpkMuted = AutomationSound.SpeakersMutedForVerification;
        try
        {
            var soundCalls = new List<string>();
            AutomationSteps.CallsForVerification = soundCalls;
            AutomationSound.HasMicrophoneForVerification = true;
            AutomationSound.HasSpeakersForVerification = true;
            AutomationSound.MicrophoneMutedForVerification = false;
            AutomationSound.SpeakersMutedForVerification = false;

            var qc = new QuickControlsController();
            var tiles = qc.BuildTiles(null, QuickControlsConfig.Read(), includeHidden: true);
            var mic = tiles.FirstOrDefault(t => t.Id == "sound.microphone");
            var spk = tiles.FirstOrDefault(t => t.Id == "sound.speakers");
            check(mic != null && spk != null && mic.Active && spk.Active, "KEY-03 microphone and speakers tiles appear on any PC");
            await mic.ToggleAsync(CancellationToken.None);
            await spk.ToggleAsync(CancellationToken.None);
            check(soundCalls.Contains("sound.microphone mute") && soundCalls.Contains("sound.speakers mute"), "KEY-03 clicking tiles mutes microphone and speakers");
        }
        finally
        {
            AutomationSteps.CallsForVerification = prevCalls;
            AutomationSound.HasMicrophoneForVerification = prevHasMic;
            AutomationSound.HasSpeakersForVerification = prevHasSpk;
            AutomationSound.MicrophoneMutedForVerification = prevMicMuted;
            AutomationSound.SpeakersMutedForVerification = prevSpkMuted;
        }

        // KEY-04: On-screen notices (each kind once, fullscreen suppression, second display at 150% scale)
        var shown = new List<string>();
        var prevShown = ScreenNotice.ShownForVerification;
        var prevFs = ScreenNotice.FullscreenForVerification;
        try
        {
            ScreenNotice.ShownForVerification = (k, t, m) => shown.Add($"{k}:{t}:{m}");
            ScreenNotice.FullscreenForVerification = false;

            NoticeSettings.Write(new NoticeData(On: false));
            ScreenNotice.Show("caps_lock", "Caps Lock", "On");
            check(shown.Count == 0, "KEY-04 notices do nothing while off");

            NoticeSettings.Write(new NoticeData(On: true, Position: NoticePosition.BottomRight, DurationSeconds: 3, Display: NoticeDisplay.All, ShowOverFullscreen: false));
            foreach (var (id, label) in NoticeSettings.AllKinds)
                ScreenNotice.Show(id, label, "Changed");
            check(shown.Count == NoticeSettings.AllKinds.Length, $"KEY-04 every notice kind ({NoticeSettings.AllKinds.Length}) fires when enabled");

            shown.Clear();
            ScreenNotice.FullscreenForVerification = true;
            ScreenNotice.Show("caps_lock", "Caps Lock", "On");
            check(shown.Count == 0, "KEY-04 suppressed over full-screen program unless chosen");

            // Placement on a second display at 150% scale: work area (1920, 0, 2560, 1440) -> DIPs (1280, 0, 1706.67, 960)
            var (left, top) = ScreenNotice.ComputePlacement(new Rectangle(1920, 0, 2560, 1440), 1.5, 200, 60, NoticePosition.BottomRight);
            check(Math.Abs(left - (1280 + 2560 / 1.5 - 200 - 24)) < 1.0 && Math.Abs(top - (1440 / 1.5 - 60 - 24)) < 1.0,
                $"KEY-04 placement on second display at 150% scale ({left}, {top})");

            NoticeSettings.Write(new NoticeData(On: false));
        }
        finally
        {
            ScreenNotice.ShownForVerification = prevShown;
            ScreenNotice.FullscreenForVerification = prevFs;
        }
    }
}
#endif
