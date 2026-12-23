// KEY-01 (docs/TOOLKIT.md): special laptop keys in Pathweft's helper. Reads LENOVO_UTILITY_EVENT numbers from the hardware
// service's laptop_keys request only while the switch is on, detects double presses within 500 ms, runs built-in actions or
// chosen automations, and leaves keys alone while Lenovo Hotkeys runs. Ported from Lenovo Legion Toolkit
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b): Lib/Listeners/SpecialKeyListener.cs,
// Lib/Enums.cs (SpecialKey), Lib/SoftwareDisabler/FnKeysDisabler.cs.
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace FileExplorer.Thermals;

internal sealed record SpecialKeyBinding(int Key, string Single = null, string Double = null);

/// specialkeys.json: read whole and written atomically; a damaged file is kept beside it.
internal static class SpecialKeyStore
{
    internal sealed record Contents(bool On, SpecialKeyBinding[] Keys);

    static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    internal static string FilePath => Path.Combine(Settings.Dir, "specialkeys.json");

    internal static Contents Read(out string damaged)
    {
        damaged = null;
        string text;
        try { text = File.ReadAllText(FilePath); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(false, []); }
        try
        {
            var c = JsonSerializer.Deserialize<Contents>(text, Format);
            if (c?.Keys != null) return c;
        }
        catch (JsonException) { }
        damaged = FilePath + ".damaged";
        if (File.GetLastWriteTimeUtc(damaged) != File.GetLastWriteTimeUtc(FilePath))
            File.Copy(FilePath, damaged, overwrite: true);
        return new(false, []);
    }

    internal static Contents Read() => Read(out _);

    internal static void Write(Contents contents)
    {
        Directory.CreateDirectory(Settings.Dir);
        string partial = FilePath + ".new";
        File.WriteAllText(partial, JsonSerializer.Serialize(contents, Format));
        File.Move(partial, FilePath, overwrite: true);
    }
}

internal static class SpecialKeys
{
    internal const int FnF9 = 1, FnLockOn = 2, FnLockOff = 3, FnPrtSc = 4, CameraOn = 12, CameraOff = 13, FnR = 16;
    internal const int SpectrumOff = 24, Spectrum1 = 25, Spectrum2 = 26, Spectrum3 = 38;
    internal const int SpectrumPreset1 = 32, SpectrumPreset6 = 37;
    internal const int FnF8Touchpad = 41, FnN = 42, FnPrtSc2 = 45, FnF4 = 62, FnF8 = 63;
    internal const int WhiteOff = 64, White1 = 65, White2 = 66, FnR2 = 0x0041002A;

    internal static readonly TimeSpan DoubleWindow = TimeSpan.FromMilliseconds(500);

    static readonly Dictionary<int, string> KnownNames = new()
    {
        [FnF9] = "Fn+F9", [FnLockOn] = "Fn lock on", [FnLockOff] = "Fn lock off",
        [FnPrtSc] = "Fn+PrtSc", [FnPrtSc2] = "Fn+PrtSc",
        [CameraOn] = "Camera on", [CameraOff] = "Camera off",
        [FnR] = "Fn+R", [FnR2] = "Fn+R",
        [SpectrumOff] = "Keyboard backlight off", [Spectrum1] = "Keyboard backlight low",
        [Spectrum2] = "Keyboard backlight medium", [Spectrum3] = "Keyboard backlight high",
        [32] = "Keyboard profile 1", [33] = "Keyboard profile 2", [34] = "Keyboard profile 3",
        [35] = "Keyboard profile 4", [36] = "Keyboard profile 5", [37] = "Keyboard profile 6",
        [FnF8Touchpad] = "Fn+F8 (Touchpad)", [FnN] = "Fn+N",
        [FnF4] = "Fn+F4 (Microphone)", [FnF8] = "Fn+F8 (Airplane mode)",
        [WhiteOff] = "Keyboard backlight off", [White1] = "Keyboard backlight low", [White2] = "Keyboard backlight high",
    };

    internal static string KeyName(int key) => KnownNames.TryGetValue(key, out var name) ? name : $"Key #{key}";

    internal static string DefaultDescription(int key) => key switch
    {
        FnR or FnR2 => "Next refresh rate",
        FnPrtSc or FnPrtSc2 => "Screen snip",
        FnF4 => "Mute or unmute microphone",
        FnF8 => "Toggle airplane mode",
        FnF8Touchpad => "Toggle touchpad",
        _ => "Nothing",
    };

    static readonly object Sync = new();
    static NetworkClient pipe;
    static CancellationTokenSource loopStop;
    static FileSystemWatcher watcher;
    static Timer pendingTimer;
    static int? pendingKey;
    static string pendingSingle;
    static long lastSeq;

#if DEBUG
    internal static bool? HotkeysRunningForVerification;
    internal static Action<string> ActionForVerification;
#endif

    internal static bool IsLenovoHotkeysRunning()
    {
#if DEBUG
        if (HotkeysRunningForVerification is { } fake) return fake;
#endif
        string[] names = ["LenovoUtilityUI", "LenovoUtilityService", "LenovoSmartKey"];
        foreach (string n in names)
        {
            var procs = Process.GetProcessesByName(n);
            bool any = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            if (any) return true;
        }
        try
        {
            foreach (var p in Process.GetProcessesByName("utility"))
            {
                using (p)
                {
                    if (string.Equals(p.MainModule?.FileVersionInfo.FileDescription, "Lenovo Hotkeys", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        catch (Exception) { }
        return false;
    }

    internal static void Start()
    {
        lock (Sync)
        {
            if (watcher != null) return;
            Directory.CreateDirectory(Settings.Dir);
            watcher = new FileSystemWatcher(Settings.Dir, "specialkeys.json") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime };
            watcher.Changed += (_, _) => SyncLoop();
            watcher.Created += (_, _) => SyncLoop();
            watcher.Renamed += (_, _) => SyncLoop();
            watcher.EnableRaisingEvents = true;
            SyncLoop();
        }
    }

    internal static void Stop()
    {
        lock (Sync)
        {
            watcher?.Dispose();
            watcher = null;
            CancelPendingLocked();
            loopStop?.Cancel();
            loopStop?.Dispose();
            loopStop = null;
        }
    }

    internal static void SyncLoop()
    {
        lock (Sync)
        {
            bool on = SpecialKeyStore.Read().On;
            if (on && loopStop == null)
            {
                loopStop = new CancellationTokenSource();
                var token = loopStop.Token;
                _ = Task.Run(() => PollLoopAsync(token), token);
            }
            else if (!on && loopStop != null)
            {
                CancelPendingLocked();
                loopStop.Cancel();
                loopStop.Dispose();
                loopStop = null;
            }
        }
    }

    static NetworkClient KeysPipe() => pipe ??= new NetworkClient(HardwareClient.Shared.PipeName, "hardware service");

    /// Waits once for the next special key press from the hardware service (for Settings "Add key").
    internal static async Task<int?> DiscoverNextAsync(CancellationToken cancel)
    {
        try
        {
            var p = new NetworkClient(HardwareClient.Shared.PipeName, "hardware service");
            var first = await p.RequestAsync("laptop_keys", new { after = long.MaxValue }, cancel).ConfigureAwait(false);
            long seq = first.HasValue && first.Value.TryGetProperty("seq", out var sv) && sv.TryGetInt64(out long s) ? s : 0;
            var next = await p.RequestAsync("laptop_keys", new { after = seq }, cancel).ConfigureAwait(false);
            if (next.HasValue && next.Value.TryGetProperty("keys", out var kv) && kv.ValueKind == JsonValueKind.Array)
                foreach (var item in kv.EnumerateArray())
                    if (item.TryGetProperty("key", out var k) && k.TryGetInt32(out int code))
                        return code;
        }
        catch (Exception) { }
        return null;
    }

    static async Task PollLoopAsync(CancellationToken cancel)
    {
        // Sync initial sequence so old buffered keys before turning on are not replayed.
        try
        {
            var init = await KeysPipe().RequestAsync("laptop_keys", new { after = long.MaxValue }, cancel).ConfigureAwait(false);
            if (init.HasValue && init.Value.TryGetProperty("seq", out var sv) && sv.TryGetInt64(out long s))
                lastSeq = s;
        }
        catch (Exception) { }

        while (!cancel.IsCancellationRequested)
        {
            try
            {
                var root = await KeysPipe().RequestAsync("laptop_keys", new { after = lastSeq }, cancel).ConfigureAwait(false);
                if (root.HasValue)
                {
                    if (root.Value.TryGetProperty("seq", out var sv) && sv.TryGetInt64(out long s)) lastSeq = s;
                    if (root.Value.TryGetProperty("keys", out var kv) && kv.ValueKind == JsonValueKind.Array)
                        foreach (var item in kv.EnumerateArray())
                            if (item.TryGetProperty("key", out var k) && k.TryGetInt32(out int code))
                                HandleKey(code);
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { break; }
            catch (Exception) { try { await Task.Delay(2000, cancel).ConfigureAwait(false); } catch (OperationCanceledException) { break; } }
        }
    }

    internal static void HandleKey(int key)
    {
        var store = SpecialKeyStore.Read();
        if (!store.On || IsLenovoHotkeysRunning()) return;
        if (HandleNoticeOnly(key)) return;

        var binding = store.Keys.FirstOrDefault(b => b.Key == key);
        string single = binding?.Single;
        string dbl = binding?.Double;
        bool hasDouble = !string.IsNullOrEmpty(dbl) && dbl != "none";

        lock (Sync)
        {
            if (pendingKey == key && pendingTimer != null)
            {
                CancelPendingLocked();
                DispatchAction(key, dbl, isDouble: true);
                return;
            }
            if (pendingTimer != null)
            {
                int prevKey = pendingKey.Value;
                string prevSingle = pendingSingle;
                CancelPendingLocked();
                DispatchAction(prevKey, prevSingle, isDouble: false);
            }
            if (!hasDouble)
            {
                DispatchAction(key, single, isDouble: false);
                return;
            }
            pendingKey = key;
            pendingSingle = single;
            pendingTimer = new Timer(_ => FlushPending(), null, (int)DoubleWindow.TotalMilliseconds, Timeout.Infinite);
        }
    }

    static void FlushPending()
    {
        int key;
        string single;
        lock (Sync)
        {
            if (pendingKey == null) return;
            key = pendingKey.Value;
            single = pendingSingle;
            CancelPendingLocked();
        }
        DispatchAction(key, single, isDouble: false);
    }

    static void CancelPendingLocked()
    {
        pendingTimer?.Dispose();
        pendingTimer = null;
        pendingKey = null;
        pendingSingle = null;
    }

    static bool HandleNoticeOnly(int key)
    {
        switch (key)
        {
            case FnLockOn: Notices.ScreenNotice.Show("fn_lock", "Fn lock", "On"); return true;
            case FnLockOff: Notices.ScreenNotice.Show("fn_lock", "Fn lock", "Off"); return true;
            case CameraOn: Notices.ScreenNotice.Show("camera", "Camera", "On"); return true;
            case CameraOff: Notices.ScreenNotice.Show("camera", "Camera", "Off"); return true;
            case SpectrumOff or WhiteOff: Notices.ScreenNotice.Show("keyboard_light", "Keyboard light", "Off"); return true;
            case Spectrum1 or White1: Notices.ScreenNotice.Show("keyboard_light", "Keyboard light", "Low"); return true;
            case Spectrum2: Notices.ScreenNotice.Show("keyboard_light", "Keyboard light", "Medium"); return true;
            case Spectrum3 or White2: Notices.ScreenNotice.Show("keyboard_light", "Keyboard light", "High"); return true;
            case >= SpectrumPreset1 and <= SpectrumPreset6:
                Notices.ScreenNotice.Show("keyboard_light", "Keyboard light", $"Profile {key - SpectrumPreset1 + 1}");
                return true;
            default: return false;
        }
    }

    static void DispatchAction(int key, string action, bool isDouble)
    {
        if (action == "none") return;
#if DEBUG
        if (ActionForVerification != null)
        {
            ActionForVerification($"{key}:{(isDouble ? "double" : "single")}:{(string.IsNullOrEmpty(action) ? "default" : action)}");
            return;
        }
#endif
        if (!string.IsNullOrEmpty(action) && action.StartsWith("automation:", StringComparison.Ordinal))
        {
            string id = action["automation:".Length..];
            _ = Task.Run(async () =>
            {
                var run = await Automations.AutomationRunner.RunByHandAsync(id, Automations.AutomationSteps.Of, Automations.AutomationHost.Notice, CancellationToken.None, KeyName(key)).ConfigureAwait(false);
                Notices.ScreenNotice.Show("special_keys", KeyName(key), run.Failed.Length == 0 ? "Automation ran" : string.Join(" ", run.Failed));
            });
            return;
        }
        if (isDouble) return; // built-in actions only apply to single press
        RunBuiltIn(key);
    }

    static void RunBuiltIn(int key)
    {
        switch (key)
        {
            case FnR or FnR2:
                DisplayActions.NextRate();
                break;
            case FnPrtSc or FnPrtSc2:
                try { Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true }); }
                catch (Exception) { }
                break;
            case FnF4:
                bool muted = Automations.AutomationSound.IsMicrophoneMuted() == true;
                Automations.AutomationSound.SetMicrophoneMuted(!muted);
                Notices.ScreenNotice.Show("microphone", "Microphone", !muted ? "Muted" : "Unmuted");
                break;
            case FnF8:
                bool on = Automations.AutomationRadios.IsAirplaneModeOn() == true;
                Automations.AutomationRadios.SetAirplaneMode(!on);
                Notices.ScreenNotice.Show("airplane_mode", "Airplane mode", !on ? "On" : "Off");
                break;
            case FnF8Touchpad:
                DisplayActions.ToggleTouchpad();
                Notices.ScreenNotice.Show("touchpad", "Touchpad", DisplayActions.TouchpadLocked() == true ? "Locked" : "Unlocked");
                break;
        }
    }
}
