// KEY-01 (docs/TOOLKIT.md): special laptop keys in Pathweft's helper. Reads LENOVO_UTILITY_EVENT numbers from the hardware
// service's laptop_keys request only while the switch is on, detects double presses within 500 ms, runs built-in actions or
// chosen automations, and leaves keys alone while Lenovo Hotkeys or the toolkit runs. Ported from Lenovo Legion Toolkit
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

    static readonly object CacheSync = new();
    static Contents lastGood = new(false, []);

    internal static string FilePath => Path.Combine(Settings.Dir, "specialkeys.json");
    internal static string DiscoverLockPath => Path.Combine(Settings.Dir, "specialkeys-discover.lock");

    internal static Contents Read(out string damaged)
    {
        damaged = null;
        string text;
        try { text = File.ReadAllText(FilePath); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            var empty = new Contents(false, []);
            lock (CacheSync) lastGood = empty;
            return empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (CacheSync) return lastGood;
        }
        try
        {
            var c = JsonSerializer.Deserialize<Contents>(text, Format);
            if (c?.Keys != null)
            {
                c = c with { Keys = c.Keys.Where(k => k != null).DistinctBy(k => k.Key).ToArray() };
                lock (CacheSync) lastGood = c;
                return c;
            }
        }
        catch (JsonException) { }
        damaged = FilePath + ".damaged";
        try
        {
            if (File.GetLastWriteTimeUtc(damaged) != File.GetLastWriteTimeUtc(FilePath))
                File.Copy(FilePath, damaged, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new(false, []);
    }

    internal static Contents Read() => Read(out _);

    internal static void Write(Contents contents)
    {
        Directory.CreateDirectory(Settings.Dir);
        string partial = FilePath + ".new";
        File.WriteAllText(partial, JsonSerializer.Serialize(contents, Format));
        File.Move(partial, FilePath, overwrite: true);
        lock (CacheSync) lastGood = contents;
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

    /// What Pathweft can do itself, for any key and for one press or two; Key is the one that does it by default.
    internal static readonly (string Id, string Name, int Key)[] BuiltIns =
    [
        ("do:refresh_rate", "Next refresh rate", FnR),
        ("do:snip", "Screen snip", FnPrtSc),
        ("do:microphone", "Toggle microphone", FnF4),
        ("do:airplane_mode", "Toggle airplane mode", FnF8),
        ("do:touchpad", "Toggle touchpad", FnF8Touchpad),
    ];

    internal static string DefaultDescription(int key)
    {
        int usual = key switch { FnR2 => FnR, FnPrtSc2 => FnPrtSc, _ => key };
        return BuiltIns.FirstOrDefault(b => b.Key == usual).Name ?? "Nothing";
    }

    sealed class PendingPress(int key, string single)
    {
        internal int Key { get; } = key;
        internal string Single { get; } = single;
        internal Timer Timer { get; set; }
    }

    static readonly object Sync = new();
    static NetworkClient pipe;
    static CancellationTokenSource loopStop;
    static FileSystemWatcher watcher;
    static SpecialKeyStore.Contents cachedStore = new(false, []);
    static PendingPress pending;
    static long lastSeq;
    static string otherCached;
    static long otherCheckedAt;

#if DEBUG
    /// "" for none.
    internal static string OtherProgramForVerification;
    internal static Action<string> ActionForVerification;
    internal static string PipeNameForVerification;
    internal static void ReloadForVerification() { lock (Sync) cachedStore = SpecialKeyStore.Read(); }
#endif

    /// The running program that answers these keys itself, or null. With two of them a key would act twice.
    /// A page may show an answer up to two seconds old; a key acts only on a fresh one.
    internal static string OtherProgram(bool fresh = false)
    {
#if DEBUG
        if (OtherProgramForVerification is { } fake) return fake.Length == 0 ? null : fake;
#endif
        long now = Environment.TickCount64;
        if (!fresh && now - otherCheckedAt < 2000) return otherCached;
        var toolkit = Process.GetProcessesByName("Lenovo Legion Toolkit");
        foreach (var p in toolkit) p.Dispose();
        string other = CheckLenovoHotkeysProcess() ? "Lenovo Hotkeys" : toolkit.Length > 0 ? "Lenovo Legion Toolkit" : null;
        otherCached = other;
        otherCheckedAt = now;
        return other;
    }

    static bool CheckLenovoHotkeysProcess()
    {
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
        NetworkClient oldPipe;
        lock (Sync)
        {
            watcher?.Dispose();
            watcher = null;
            CancelPendingLocked();
            loopStop?.Cancel();
            loopStop?.Dispose();
            loopStop = null;
            oldPipe = pipe;
            pipe = null;
        }
        oldPipe?.Dispose();
    }

    /// Helper-only: reloads specialkeys.json into memory and starts/stops the service reader loop.
    internal static void SyncLoop()
    {
        var store = SpecialKeyStore.Read();
        lock (Sync)
        {
            cachedStore = store;
            if (!store.On) CancelPendingLocked(); // a first press waiting for its second does nothing any more
            bool wanted = store.On || Notices.ScreenNotice.WantsKeys;
            if (wanted && loopStop == null)
            {
                loopStop = new CancellationTokenSource();
                var token = loopStop.Token;
                _ = Task.Run(() => PollLoopAsync(token), token);
            }
            else if (!wanted && loopStop != null)
            {
                CancelPendingLocked();
                loopStop.Cancel();
                loopStop.Dispose();
                loopStop = null;
            }
        }
    }

    static string PipeName()
    {
#if DEBUG
        if (!string.IsNullOrEmpty(PipeNameForVerification)) return PipeNameForVerification;
#endif
        return HardwareClient.Shared.PipeName;
    }

    static NetworkClient KeysPipe() => pipe ??= new NetworkClient(PipeName(), "hardware service");

    /// Checks whether the laptop's firmware reports LENOVO_UTILITY_EVENT.
    internal static async Task<bool> IsSupportedAsync(CancellationToken cancel)
    {
        try
        {
            using var p = new NetworkClient(PipeName(), "hardware service");
            var res = await p.RequestAsync("laptop_keys", new { after = -1L }, cancel).ConfigureAwait(false);
            return res.HasValue && res.Value.TryGetProperty("supported", out var sv) && sv.ValueKind == JsonValueKind.True;
        }
        catch (Exception) { return false; }
    }

    /// Waits in repeated 10 s calls until a special key is pressed or cancelled. Creates a discovery lock file
    /// in Settings.Dir so the helper ignores the pressed key while Add key is waiting.
    internal static async Task<int?> DiscoverNextAsync(CancellationToken cancel)
    {
        using var hold = HeldFile.Hold(SpecialKeyStore.DiscoverLockPath);
        try
        {
            using var p = new NetworkClient(PipeName(), "hardware service");
            var first = await p.RequestAsync("laptop_keys", new { after = -1L }, cancel).ConfigureAwait(false);
            long seq = first.HasValue && first.Value.TryGetProperty("seq", out var sv) && sv.TryGetInt64(out long s) ? s : 0;
            while (!cancel.IsCancellationRequested)
            {
                var next = await p.RequestAsync("laptop_keys", new { after = seq }, cancel).ConfigureAwait(false);
                if (next.HasValue)
                {
                    if (next.Value.TryGetProperty("seq", out var nsv) && nsv.TryGetInt64(out long ns)) seq = ns;
                    if (next.Value.TryGetProperty("keys", out var kv) && kv.ValueKind == JsonValueKind.Array)
                        foreach (var item in kv.EnumerateArray())
                            if (item.TryGetProperty("key", out var k) && k.TryGetInt32(out int code))
                                return code;
                }
                await Task.Delay(100, cancel).ConfigureAwait(false); // a third waiter is answered at once
            }
        }
        catch (Exception) { }
        return null;
    }

    static bool IsDiscovering() => HeldFile.IsHeld(SpecialKeyStore.DiscoverLockPath);

    static async Task PollLoopAsync(CancellationToken cancel)
    {
        // -1 until the service answers: its present number, and none of the keys pressed before.
        lastSeq = -1;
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
                    // Answered at once without waiting: the laptop does not report its keys (asked again later), or others wait too.
                    bool supported = root.Value.TryGetProperty("supported", out var sup) && sup.ValueKind == JsonValueKind.True;
                    await Task.Delay(supported ? 50 : 30_000, cancel).ConfigureAwait(false);
                }
                else await Task.Delay(2000, cancel).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { break; }
            catch (Exception) { try { await Task.Delay(2000, cancel).ConfigureAwait(false); } catch (OperationCanceledException) { break; } }
        }
    }

    internal static void HandleKey(int key)
    {
        SpecialKeyStore.Contents store;
        lock (Sync) store = cachedStore;
        if (IsDiscovering() || OtherProgram(fresh: true) != null) return;

        // The notices have a switch of their own (KEY-04); what a key does belongs to this one.
        ShowKeyNotice(key);
        if (!store.On) return;

        var binding = store.Keys.FirstOrDefault(b => b.Key == key);
        string single = binding?.Single;
        string dbl = binding?.Double;
        bool hasDouble = !string.IsNullOrEmpty(dbl) && dbl != "none";

        (int Key, string Action, bool IsDouble)? immediate = null;
        (int Key, string Action, bool IsDouble)? flushed = null;

        lock (Sync)
        {
            if (pending != null && pending.Key == key)
            {
                CancelPendingLocked();
                immediate = (key, dbl, true);
            }
            else
            {
                if (pending != null)
                {
                    flushed = (pending.Key, pending.Single, false);
                    CancelPendingLocked();
                }
                if (!hasDouble)
                {
                    immediate = (key, single, false);
                }
                else
                {
                    var state = new PendingPress(key, single);
                    pending = state;
                    state.Timer = new Timer(_ => FlushPending(state), null, (int)DoubleWindow.TotalMilliseconds, Timeout.Infinite);
                }
            }
        }

        if (flushed is { } f) DispatchAction(f.Key, f.Action, f.IsDouble);
        if (immediate is { } m) DispatchAction(m.Key, m.Action, m.IsDouble);
    }

    static void FlushPending(PendingPress state)
    {
        lock (Sync)
        {
            if (!ReferenceEquals(pending, state)) return;
            CancelPendingLocked();
            if (!cachedStore.On) return;
        }
        // Half a second has passed: another program may have taken the keys over, or Add key may be waiting for one.
        if (IsDiscovering() || OtherProgram(fresh: true) != null) return;
        DispatchAction(state.Key, state.Single, isDouble: false);
    }

    static void CancelPendingLocked()
    {
        if (pending == null) return;
        pending.Timer?.Dispose();
        pending = null;
    }

    static void ShowKeyNotice(int key)
    {
        switch (key)
        {
            case FnLockOn: Notices.ScreenNotice.Show("fn_lock", "Fn lock", "On"); break;
            case FnLockOff: Notices.ScreenNotice.Show("fn_lock", "Fn lock", "Off"); break;
            case CameraOn: Notices.ScreenNotice.Show("camera", "Camera", "On"); break;
            case CameraOff: Notices.ScreenNotice.Show("camera", "Camera", "Off"); break;
            case SpectrumOff or WhiteOff: Notices.ScreenNotice.Show("keyboard_light", "Keyboard light", "Off"); break;
            case Spectrum1 or White1: Notices.ScreenNotice.Show("keyboard_light", "Keyboard light", "Low"); break;
            case Spectrum2: Notices.ScreenNotice.Show("keyboard_light", "Keyboard light", "Medium"); break;
            case Spectrum3 or White2: Notices.ScreenNotice.Show("keyboard_light", "Keyboard light", "High"); break;
            case >= SpectrumPreset1 and <= SpectrumPreset6:
                Notices.ScreenNotice.Show("keyboard_light", "Keyboard light", $"Profile {key - SpectrumPreset1 + 1}");
                break;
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
        if (BuiltIns.FirstOrDefault(b => b.Id == action) is { Id: not null } chosen) { RunBuiltIn(chosen.Key); return; }
        if (isDouble) return; // a key's usual job is for one press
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
                break;
            case FnF8:
                if (Automations.AutomationRadios.IsAirplaneModeOn() is not bool on) break;
                string refused = Automations.AutomationRadios.SetAirplaneMode(!on);
                Notices.ScreenNotice.Show("airplane_mode", "Airplane mode", refused ?? (!on ? "On" : "Off"));
                break;
            case FnF8Touchpad:
                bool? before = DisplayActions.TouchpadLocked();
                DisplayActions.ToggleTouchpad();
                // Windows writes the new state a moment after the key.
                for (int i = 0; i < 20 && DisplayActions.TouchpadLocked() == before; i++) Thread.Sleep(50);
                if (DisplayActions.TouchpadLocked() is bool locked) Notices.ScreenNotice.Show("touchpad", "Touchpad", locked ? "Locked" : "Unlocked");
                break;
        }
    }
}
