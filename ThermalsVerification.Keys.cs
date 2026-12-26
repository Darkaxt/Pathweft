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
        var prevOther = SpecialKeys.OtherProgramForVerification;
        try
        {
            SpecialKeys.ActionForVerification = actions.Add;
            SpecialKeys.OtherProgramForVerification = "";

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
            foreach (string other in new[] { "Lenovo Hotkeys", "Lenovo Legion Toolkit" })
            {
                SpecialKeys.OtherProgramForVerification = other;
                SpecialKeys.HandleKey(SpecialKeys.FnR);
                check(actions.Count == 0, "KEY-01 leaves keys alone while " + other + " runs");
            }

            // A first press that waits for a second one: switched off, or taken over by another program meanwhile, it does nothing.
            SpecialKeys.OtherProgramForVerification = "";
            SpecialKeys.HandleKey(SpecialKeys.FnF9);
            SpecialKeys.OtherProgramForVerification = "Lenovo Hotkeys";
            await Task.Delay(700);
            check(actions.Count == 0, "KEY-01 a press still waiting is dropped when another program takes the keys over");
            SpecialKeys.OtherProgramForVerification = "";
            SpecialKeys.HandleKey(SpecialKeys.FnF9);
            SpecialKeyStore.Write(SpecialKeyStore.Read() with { On = false });
            SpecialKeys.ReloadForVerification();
            await Task.Delay(700);
            check(actions.Count == 0, "KEY-01 a press still waiting is dropped when the switch goes off");

            // An action of Pathweft's own on another key's two presses runs that action; two presses without a choice run nothing.
            SpecialKeys.OtherProgramForVerification = "";
            SpecialKeyStore.Write(new(true, [new(SpecialKeys.FnN, "none", "do:refresh_rate")]));
            SpecialKeys.ReloadForVerification();
            SpecialKeys.ActionForVerification = null;
            var prevCallsRate = DisplayActions.CallsForVerification; var prevRates = DisplayActions.RatesForVerification;
            try
            {
                DisplayActions.CallsForVerification = []; DisplayActions.RatesForVerification = (60, [60, 120]);
                SpecialKeys.HandleKey(SpecialKeys.FnN); SpecialKeys.HandleKey(SpecialKeys.FnN);
                check(DisplayActions.CallsForVerification.Contains("rate 120"), "KEY-01 two presses run one of Pathweft's own actions: " + string.Join(", ", DisplayActions.CallsForVerification));
            }
            finally { DisplayActions.CallsForVerification = prevCallsRate; DisplayActions.RatesForVerification = prevRates; SpecialKeys.ActionForVerification = actions.Add; }

            // Damaged store backup
            File.WriteAllText(SpecialKeyStore.FilePath, "{ bad json");
            var recovered = SpecialKeyStore.Read(out string damaged);
            check(!recovered.On && recovered.Keys.Length == 0 && damaged != null && File.Exists(damaged), "KEY-01 damaged specialkeys.json is backed up");
            SpecialKeyStore.Write(new(false, []));
        }
        finally
        {
            SpecialKeys.ActionForVerification = prevAction;
            SpecialKeys.OtherProgramForVerification = prevOther;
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
                int required = ScreenNotice.WsExNoActivate | ScreenNotice.WsExTransparent | ScreenNotice.WsExToolWindow | 0x00080000; // layered
                check((ex & required) == required && !win.IsActive, $"KEY-04 real notice window has click-through non-activating styles (0x{ex:X}) and never activates");
                LaptopPicture((FrameworkElement)win.Content, (int)Math.Ceiling(win.ActualWidth), (int)Math.Ceiling(win.ActualHeight), "notice");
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
