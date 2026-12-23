#if DEBUG
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using FileExplorer.Automations;
using FileExplorer.Notices;
using FileExplorer.StartMenu;
using FileExplorer.Thermals;
using Rectangle = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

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
            SpecialKeys.ReloadForVerification();
            SpecialKeys.HandleKey(SpecialKeys.FnR);
            check(actions.Count == 0, "KEY-01 switch off does nothing");

            // Switch on, single press without double action: acts immediately
            SpecialKeyStore.Write(new(true, [
                new(SpecialKeys.FnR, "", null),
                new(SpecialKeys.FnF9, "automation:a1", "automation:a2"),
                new(SpecialKeys.FnN, "none", "automation:a3"),
                new(999, "automation:unknown", null),
                new(SpecialKeys.CameraOn, "automation:cam", null),
            ]));
            SpecialKeys.ReloadForVerification();
            SpecialKeys.HandleKey(SpecialKeys.FnR);
            check(actions.Count == 1 && actions[0] == $"{SpecialKeys.FnR}:single:default", "KEY-01 single press without double action acts at once");

            // Status key with a bound automation still runs its automation
            actions.Clear();
            SpecialKeys.HandleKey(SpecialKeys.CameraOn);
            check(actions.Count == 1 && actions[0] == $"{SpecialKeys.CameraOn}:single:automation:cam", "KEY-01 status key can also run a bound automation");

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

            // Real pipe path check if fake hardware service pipe is running in this scenario
            string fakePipe = Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_PIPE");
            if (!string.IsNullOrEmpty(fakePipe))
            {
                using var client = new NetworkClient(fakePipe, "hardware service");
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var rNeg = await client.RequestAsync("laptop_keys", new { after = -1L }, cts.Token);
                var rHigh = await client.RequestAsync("laptop_keys", new { after = 999999L }, cts.Token);
                check(rNeg.HasValue && rNeg.Value.TryGetProperty("seq", out _) && rHigh.HasValue && rHigh.Value.TryGetProperty("seq", out _),
                    "KEY-01 laptop_keys answers immediately for after < 0 and after > seq");
                bool unknownRefused = false;
                try { var bad = await client.RequestAsync("laptop_unknown_op_238", new { }, cts.Token); unknownRefused = !bad.HasValue; }
                catch (Exception) { unknownRefused = true; }
                check(unknownRefused, "KEY-01 fake service refuses unknown laptop request");
            }
        }
        finally
        {
            SpecialKeys.ActionForVerification = prevAction;
            SpecialKeys.HotkeysRunningForVerification = prevHotkeys;
        }

        // KEY-03: Microphone and speakers quick controls tiles through snapshot + fakes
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
            var snap = new QuickControlsSnapshot(null, ThermalsSettings.Read(), false, false, false, false, HardwareReading.Empty, null, false,
                HasMicrophone: true, MicrophoneMuted: false, HasSpeakers: true, SpeakersMuted: false);
            var tiles = qc.BuildTiles(snap, QuickControlsConfig.Read(), includeHidden: true);
            var mic = tiles.FirstOrDefault(t => t.Id == "sound.microphone");
            var spk = tiles.FirstOrDefault(t => t.Id == "sound.speakers");
            check(mic != null && spk != null && mic.Active && spk.Active, "KEY-03 microphone and speakers tiles come from snapshot on any PC");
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

        // KEY-04: On-screen notices (each kind once, fullscreen suppression, pixel placement at 150% scale, real window styles offscreen)
        var shown = new List<string>();
        var prevShown = ScreenNotice.ShownForVerification;
        var prevFs = ScreenNotice.FullscreenForVerification;
        var prevOff = ScreenNotice.OffscreenForVerification;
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

            // Pixel placement on a second display at 150% scale: work area (1920, 0, 2560, 1440), 200x60 DIP -> 300x90 px, margin 36 px
            var (px, py) = ScreenNotice.ComputePlacementPx(new Rectangle(1920, 0, 2560, 1440), 1.5, 200, 60, NoticePosition.BottomRight);
            check(px == 1920 + 2560 - 300 - 36 && py == 1440 - 90 - 36, $"KEY-04 pixel placement on second display at 150% scale ({px}, {py})");

            // Real notice window kept offscreen: check native WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW and non-activation
            ScreenNotice.ShownForVerification = null;
            ScreenNotice.OffscreenForVerification = true;
            var skin = StartMenuSkin.For(StartMenuOptions.Read());
            var screen = Screen.PrimaryScreen ?? Screen.AllScreens[0];
            var win = ScreenNotice.CreateNoticeWindow(skin, screen, NoticePosition.BottomCenter, "Caps Lock", "On");
            win.Show();
            try
            {
                var hwnd = new WindowInteropHelper(win).Handle;
                int ex = ScreenNotice.GetWindowLong(hwnd, -20);
                int required = ScreenNotice.WsExNoActivate | ScreenNotice.WsExTransparent | ScreenNotice.WsExToolWindow;
                check((ex & required) == required && !win.IsActive, $"KEY-04 real notice window has click-through non-activating styles (0x{ex:X}) and never activates");
            }
            finally { win.Close(); }

            NoticeSettings.Write(new NoticeData(On: false));
        }
        finally
        {
            ScreenNotice.ShownForVerification = prevShown;
            ScreenNotice.FullscreenForVerification = prevFs;
            ScreenNotice.OffscreenForVerification = prevOff;
        }
    }
}
#endif
