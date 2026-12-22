// The laptop's pipe requests (docs/LENOVO.md, the interface): laptop_status, laptop_set and laptop_preset.
using System.Diagnostics;
using System.Text.Json;

namespace Pathweft.Hardware.Laptop;

internal sealed partial class LaptopControl
{
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(1);

    public object Dispatch(JsonElement r)
    {
        string op = r.GetProperty("op").GetString();
        if (host == null) return op == "laptop_status" ? new { ok = true, supported = false } : throw new RequestException("This PC has no Lenovo laptop controls.");
        switch (op)
        {
            case "laptop_status":
                bool again = r.TryGetProperty("fresh", out var fresh) && fresh.ValueKind == JsonValueKind.True;
                lock (answerSync) if (answer != null && Stopwatch.GetElapsedTime(answerAt) < Fresh && !again) return answer;
                return Run(() => Status(again));
            case "laptop_set": return Run(() => Changed(() => Set(r)));
            case "laptop_preset": return Run(() => Changed(() => Preset(r)));
            // Verification only (the fake host): the service's power events.
            case "laptop_resume" when polled: Resume(); return new { ok = true };
            default: throw new RequestException("unknown op");
        }
    }

    private object Run(Func<object> action)
    {
        var done = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        int phase = 0; // 0 waiting, 1 started, 2 given up: a request that timed out before it started never runs later.
        try
        {
            work.Add(() =>
            {
                if (Interlocked.CompareExchange(ref phase, 1, 0) != 0) { done.TrySetCanceled(); return; }
                try { done.SetResult(action()); }
                catch (Exception ex) { done.SetException(ex); }
            });
        }
        catch (InvalidOperationException) { throw new RequestException("the service is stopping"); }
        if (!((IAsyncResult)done.Task).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(14)))
            throw new RequestException(Interlocked.CompareExchange(ref phase, 2, 0) == 0 ? "the laptop's firmware was busy; the change was not made" : "the laptop's firmware did not answer in time");
        return done.Task.GetAwaiter().GetResult();
    }

    /// A change and the state after it. A refusal is an answer, not an error.
    private object Changed(Func<(string Outcome, string Message)> change)
    {
        Detect();
        if (has == null) return new { ok = true, outcome = "refused", message = "This PC has no Lenovo laptop controls." };
        (string outcome, string message) result;
        try { result = change(); }
        catch (LaptopException ex) { result = ("refused", ex.Message); }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { result = ("failed", ex.Message); log.Write("Laptop: a change failed: " + ex.Message); }
        return new { ok = true, result.outcome, result.message, status = Status(fresh: true) };
    }

    // The mode and the power source are read each time; the switches, limits and lights, some 30 firmware reads, at most every
    // 10 seconds unless something changed or a fresh answer was asked for.
    private static readonly TimeSpan SlowEvery = TimeSpan.FromSeconds(10);
    private long slowAt;
    private (object[] Features, LaptopLimit[] Limits, int[] Table, bool? Full, object Keyboard) slow;

    private object Status(bool fresh)
    {
        try { Detect(); }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { Failed("reading the laptop's controls", ex); }
        if (!detected) return new { ok = true, supported = false, error = lastError };
        if (has == null) return Keep(new { ok = true, supported = false });
        T Safe<T>(string what, Func<T> read, T otherwise)
        {
            try { return read(); }
            catch (Exception ex) when (LenovoIo.Failed(ex) || ex is LaptopException) { Failed(what, ex); return otherwise; }
        }
        // A mode changed outside Pathweft is noticed here too, so an automatic part acts even before its own check.
        // On the older interface it also puts the new mode's own limits back after a preset applied by hand.
        Safe("the power mode", () => { ModeEvent(); return true; }, false);
        source = Safe("the power source", Source, source);
        Safe("the running tools", Holder, null);
        var preset = config.ActivePreset;
        if (fresh || slowAt == 0 || Stopwatch.GetElapsedTime(slowAt) >= SlowEvery)
        {
            slowAt = Stopwatch.GetTimestamp();
            slow = (features.Select(f => (object)new { id = f.Id, state = Safe(f.Id, f.Get, null), states = f.States, restart = restart.Contains(f.Id) }).ToArray(),
                has.Preset == null ? [] : Safe<LaptopLimit[]>("the limits", limits.Read, []),
                fanRows.Length > 0 ? Safe<int[]>("the fan table", () => io.Do("the fan table", _ => fans.Table()), null) : null,
                has.Preset != null ? limits.FullSpeed() : null, Safe("the keyboard backlight", () => keyboard.Snapshot(config.Zones), null));
        }
        return Keep(new
        {
            ok = true, supported = true, modes = has.Modes, mode, source, tools,
            features = slow.Features, limits = slow.Limits,
            fans = fanRows.Select(f => new { id = f.Id, levels = f.LevelRpm, points = f.Points }).ToArray(),
            fan_table = slow.Table,
            fan_minimum = Cooler.LaptopFollow.Minimum,
            full_speed = slow.Full,
            presets_supported = has.Preset != null,
            keyboard = slow.Keyboard,
            precision_touchpad = features.All(f => f.Id != "touchpad_lock"),
            config = new
            {
                allow_on_battery = config.AllowOnBattery, keep_preset = config.KeepPreset, source_rule = config.SourceRule, adapter_mode = config.AdapterMode,
                battery_mode = config.BatteryMode, windows_mode = config.WindowsMode, windows = config.Windows, active = config.Active, presets = config.Presets,
            },
            preset_state = applied is { } a ? (a.Failed.Length > 0 ? "partial" : a.Id == preset?.Id ? "applied" : "other") : mode != "custom" ? "outside_custom" : tools.Length > 0 && config.KeepPreset ? "held" : "not_applied",
            preset_failed = applied?.Failed ?? [],
            last_error = lastError,
        });
    }

    private object Keep(object fresh)
    {
        lock (answerSync) { answer = fresh; answerAt = Stopwatch.GetTimestamp(); }
        return fresh;
    }

    private static string Text(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static bool? Flag(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private (string, string) Set(JsonElement r)
    {
        if (Text(r, "mode") is string wanted)
        {
            if (LenovoCapabilities.AllModes.All(m => m.Id != wanted)) throw new LaptopException("No such power mode.");
            SetMode(wanted, "by hand");
            return ("applied", null);
        }
        if (Text(r, "feature") is string id)
        {
            var feature = features.FirstOrDefault(f => f.Id == id) ?? throw new LaptopException("This laptop has no such switch.");
            string value = Text(r, "value");
            if (!feature.States.Contains(value)) throw new LaptopException("This switch takes " + string.Join(", ", feature.States) + ".");
            return SetFeature(feature, value);
        }
        if (r.TryGetProperty("keyboard", out var lights) && lights.ValueKind == JsonValueKind.Object)
        {
            if (keyboard.Set(lights, config.Zones) is { } zones) { config.Zones = zones; Save(); }
            log.Write("Laptop: the keyboard backlight was set.");
            return ("applied", null);
        }
        return SetConfig(r);
    }

    private (string, string) SetFeature(LaptopFeature feature, string value)
    {
        string before = feature.Get();
        if (before == value) return ("applied", null);
        feature.Set(value);
        string now = null;
        for (int i = 0; i < 10; i++)
        {
            now = feature.Get();
            if (now == value) break;
            Thread.Sleep(50);
        }
        bool needsRestart = feature.Restart?.Invoke(before, value) == true;
        if (now != value && !needsRestart) throw new LaptopException("The laptop did not take the change.");
        if (needsRestart && !restart.Remove(feature.Id)) restart.Add(feature.Id); // changed back before the restart: nothing waits
        log.Write($"Laptop: {feature.Id} set to {value}" + (needsRestart ? "; it applies after a restart." : "."));
        return ("applied", needsRestart ? "restart" : null);
    }

    private (string, string) SetConfig(JsonElement r)
    {
        var next = config.Clone();
        next.AllowOnBattery = Flag(r, "allow_on_battery") ?? next.AllowOnBattery;
        next.KeepPreset = Flag(r, "keep_preset") ?? next.KeepPreset;
        next.SourceRule = Flag(r, "source_rule") ?? next.SourceRule;
        next.WindowsMode = Flag(r, "windows_mode") ?? next.WindowsMode;
        string Mode(string name, string now)
        {
            if (!r.TryGetProperty(name, out var v)) return now;
            string id = v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            return string.IsNullOrEmpty(id) || id == "none" ? null : has.Modes.Contains(id) ? id : throw new LaptopException("This laptop has no such power mode.");
        }
        next.AdapterMode = Mode("adapter_mode", next.AdapterMode);
        next.BatteryMode = Mode("battery_mode", next.BatteryMode);
        if (r.TryGetProperty("windows", out var windows) && windows.ValueKind == JsonValueKind.Object)
            foreach (var p in windows.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String && LaptopConfig.WindowsChoices.Contains(p.Value.GetString()) && next.Windows.ContainsKey(p.Name)) next.Windows[p.Name] = p.Value.GetString();
        next.Normalize();
        bool keepOn = next.KeepPreset && !config.KeepPreset, windowsOn = next.WindowsMode && (!config.WindowsMode || !next.Windows.SequenceEqual(config.Windows)), ruleOn = next.SourceRule && !config.SourceRule;
        // Turning the rule on does not change the mode by itself: it acts from the next change of the power source. Read before
        // anything is kept, so a firmware that does not answer leaves the settings as they were.
        if (ruleOn) next.LastSource = Source();
        if (!Automatic) lastAc = host.SystemPower().Ac;
        config = next;
        Save();
        if (!config.KeepPreset && !config.WindowsMode) { watch?.Dispose(); watch = null; }
        string holder = Holder();
        if ((keepOn || windowsOn || ruleOn) && holder != null) return ("waiting", holder + " is running; this starts when it is closed.");
        ModeNow();
        if (windowsOn && mode != null) SetWindows(mode);
        if (keepOn && mode == "custom" && config.ActivePreset is { } preset && has.Preset != null) 
        {
            if (applied?.Id != preset.Id) Apply(preset); // not again when the look at the mode above has just written it
            return (applied?.Failed.Length > 0 ? "failed" : "applied", lastError);
        }
        return ("saved", null);
    }

    private (string, string) Preset(JsonElement r)
    {
        if (has.Preset == null) throw new LaptopException("This laptop has no Custom presets.");
        string id = Text(r, "id");
        LaptopPreset Find() => config.Presets.FirstOrDefault(p => p.Id == id) ?? throw new LaptopException("No such preset.");
        switch (Text(r, "action"))
        {
            case "save":
                LaptopPreset wanted;
                try { wanted = r.TryGetProperty("preset", out var p) ? p.Deserialize<LaptopPreset>(Protocol.Json) : null; }
                catch (JsonException) { wanted = null; }
                if (wanted == null) throw new LaptopException("The preset is not valid.");
                if (wanted.FanTable != null && !Cooler.LaptopFollow.Valid(wanted.FanTable)) throw new LaptopException("A fan table is ten levels from the firmware's lowest to 10.");
                var known = limits.Read().ToDictionary(l => l.Id);
                wanted.Values = (wanted.Values ?? new()).Where(v => known.ContainsKey(v.Key)).ToDictionary(v => v.Key, v => known[v.Key].Fit(v.Value));
                LaptopConfig.Clean(wanted);
                int at = config.Presets.FindIndex(x => x.Id == wanted.Id);
                if (at < 0 && config.Presets.Count >= LaptopConfig.MaxPresets) throw new LaptopException($"There is room for {LaptopConfig.MaxPresets} presets.");
                if (at < 0) { config.Presets.Add(wanted); config.Active = wanted.Id; } else config.Presets[at] = wanted;
                if (applied?.Id == wanted.Id) applied = ("", applied.Value.Failed); // what is in the firmware is its earlier version
                Save();
                return ("saved", null);
            case "delete":
                config.Presets.Remove(Find());
                config.Normalize();
                Save();
                return ("saved", null);
            case "choose":
                config.Active = Find().Id;
                Save();
                return config.KeepPreset && ModeNow() == "custom" && Holder() == null && applied?.Id != config.Active ? ApplyActive() : ("saved", null);
            case "apply":
                if (id != null) { config.Active = Find().Id; Save(); }
                if (config.ActivePreset == null) throw new LaptopException("There is no preset to apply.");
                if (Holder() is string holder) throw new LaptopException($"{holder} is running and writes its own preset. Close it first.");
                if (ModeNow() != "custom") throw new LaptopException("The laptop is not in Custom mode.");
                return ApplyActive();
            case "import":
                var found = LaptopConfig.FromToolkit(Text(r, "text") ?? "");
                var allowed = limits.Read().ToDictionary(l => l.Id);
                found = found.Take(LaptopConfig.MaxPresets - config.Presets.Count).ToList();
                if (found.Count == 0) throw new LaptopException($"There is room for {LaptopConfig.MaxPresets} presets.");
                foreach (var preset in found)
                {
                    preset.Values = preset.Values.Where(v => allowed.ContainsKey(v.Key)).ToDictionary(v => v.Key, v => allowed[v.Key].Fit(v.Value));
                    preset.Name = Unique(preset.Name);
                    config.Presets.Add(preset);
                }
                config.Normalize();
                Save();
                return ("saved", found.Count == 1 ? "1 preset imported." : $"{found.Count} presets imported.");
            default: throw new LaptopException("action is save, delete, choose, apply or import.");
        }
    }

    private (string, string) ApplyActive()
    {
        Apply(config.ActivePreset);
        return (applied?.Failed.Length > 0 ? "failed" : "applied", lastError);
    }

    private string Unique(string name)
    {
        string wanted = name;
        for (int n = 2; config.Presets.Any(p => p.Name == wanted); n++) wanted = $"{name} {n}";
        return wanted;
    }
}
