// The laptop's pipe requests (docs/LENOVO.md, the interface): laptop_status, laptop_set and laptop_preset.
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Pathweft.Hardware.Laptop;

internal sealed class LaptopSaveException(string message) : Exception(message);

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
            case "laptop_preset":
                if (Text(r, "action") == "defaults")
                    return Run(() =>
                    {
                        Detect();
                        if (has == null || has.Preset == null) throw new LaptopException("Custom presets are not supported.");
                        return new { ok = true, outcome = "applied", values = limits.DefaultsForMode(Text(r, "mode")), fan_table = Cooler.LaptopFollow.Default };
                    });
                return Run(() => Changed(() => Preset(r)));
            case "laptop_lights": return Run(() => Lights(r));
            case "laptop_battery": return Run(Battery);
            case "laptop_hold": return Run(() => { HandleFnHold(Flag(r, "down") == true); return new { ok = true }; });
            case "laptop_ai": return Run(() => HandleAiMode(Flag(r, "on"), Text(r, "game"), r.TryGetProperty("game", out _)));
            case "laptop_keys":
                long after = r.TryGetProperty("after", out var av) && av.ValueKind == JsonValueKind.Number && av.TryGetInt64(out long a) ? a : 0;
                return specialKeys.Wait(after);
            case "laptop_key_light":
                string keyName = r.TryGetProperty("key", out var kn) && kn.ValueKind == JsonValueKind.String ? kn.GetString() : null;
                bool lightOn = Flag(r, "on") == true;
                return Run(() => SetKeyLight(keyName, lightOn));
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
        catch (LaptopSaveException ex) { result = ("failed", ex.Message); }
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
        Safe("the running tools", () => { CheckHolder(); return true; }, false);
        var preset = config.ActivePreset;
        if (fresh || slowAt == 0 || Stopwatch.GetElapsedTime(slowAt) >= SlowEvery)
        {
            slowAt = Stopwatch.GetTimestamp();
            slow = (features.Select(f => (object)new { id = f.Id, state = Safe(f.Id, f.Get, null), states = f.States, restart = restart.Contains(f.Id) }).ToArray(),
                has.Preset == null ? [] : Safe<LaptopLimit[]>("the limits", limits.Read, []),
                fanRows.Length > 0 ? Safe<int[]>("the fan table", () => io.Do("the fan table", _ => fans.Table()), null) : null,
                has.Preset != null ? limits.FullSpeed() : null, Safe("the keyboard backlight", () => keyboard.Snapshot(config.ZonePresets, ScreenState), null));
        }
        return Keep(new
        {
            ok = true, supported = true, modes = has.Modes, mode, source, tools,
            features = slow.Features, limits = slow.Limits,
            fans = fanRows.Select(f => new { id = f.Id, levels = f.LevelRpm, points = f.Points }).ToArray(),
            fan_table = slow.Table,
            fan_minimum = LenovoLimits.PlatformFanMinimum(has),
            default_modes = limits.AvailableDefaultModes(),
            ai_supported = aiMode?.IsSupported() ?? false,
            ai_mode = config.AiMode,
            full_speed = slow.Full,
            presets_supported = has.Preset != null,
            keyboard = slow.Keyboard,
            precision_touchpad = features.All(f => f.Id != "touchpad_lock"),
            config = new
            {
                allow_on_battery = config.AllowOnBattery, keep_preset = config.KeepPreset, ai_mode = config.AiMode, source_rule = config.SourceRule, adapter_mode = config.AdapterMode,
                battery_mode = config.BatteryMode, windows_mode = config.WindowsMode, windows = config.Windows, active = config.Active,
                presets = config.Presets.Select(p => new { id = p.Id, name = p.Name, values = p.Values, fan_table = p.FanTable, full_speed = p.FullSpeed, revision = p.Revision() }).ToArray(),
            },
            preset_state = applied is { } a ? (a.Failed.Length > 0 || a.Unverified.Length > 0 ? "partial" : a.Id == preset?.Id ? "applied" : "other") : mode != "custom" ? "outside_custom" : tools.Length > 0 && config.KeepPreset ? "held" : "not_applied",
            preset_failed = applied?.Failed ?? [],
            preset_unverified = applied?.Unverified ?? [],
            graphics_notify = graphicsNotify?.LastResult is { } gn ? new { state = gn.State, attempts = gn.Attempts, @interface = gn.Interface, message = gn.Message } : null,
            last_error = lastError,
        });
    }

    // LN-23: what only Lenovo's energy driver knows about the batteries (IOCTL 0x83102138, input 0 to 2). The toolkit's
    // LENOVO_BATTERY_INFORMATION is 13 bytes, then three 16-bit words on even addresses (14, 16 and 18), 84 bytes in all.
    internal const uint BatteryCode = 0x83102138;
    internal const int BatteryBlockSize = 84, BatteryTemperatureAt = 14, BatteryMadeAt = 16, BatteryFirstUseAt = 18;
    private static readonly TimeSpan BatteryEvery = TimeSpan.FromSeconds(10);
    private object batteryAnswer;
    private long batteryAt;

    private object Battery()
    {
        if (batteryAnswer != null && Stopwatch.GetElapsedTime(batteryAt) < BatteryEvery) return batteryAnswer;
        var list = new List<object>();
        for (uint index = 0; index < 3; index++)
        {
            byte[] block;
            try { block = io.EnergyBlock(BatteryCode, index, BatteryBlockSize); }
            catch (WmiUnavailableException) { break; }
            catch (Exception ex) when (LenovoIo.Failed(ex)) { continue; }
            if (block == null) continue;
            ushort temperature = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(BatteryTemperatureAt));
            // As in the toolkit: no temperature means no battery behind this number.
            if (temperature is ushort.MinValue or ushort.MaxValue) continue;
            double celsius = (temperature - 2731.6) / 10.0;
            list.Add(new
            {
                temperature_c = celsius is >= 0 and < 150 ? Math.Round(celsius, 1) : (double?)null,
                manufactured = DecodeBatteryDate(BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(BatteryMadeAt))),
                first_used = DecodeBatteryDate(BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(BatteryFirstUseAt))),
            });
        }
        batteryAt = Stopwatch.GetTimestamp();
        return batteryAnswer = new { ok = true, batteries = list.ToArray() };
    }

    private static string DecodeBatteryDate(ushort s)
    {
        if (s < 1) return null;
        int year = (s >> 9) + 1980, month = (s >> 5) & 15, day = s & 31;
        if (year is < 2018 or > 2030 || month is < 1 or > 12 || day is < 1 || day > DateTime.DaysInMonth(year, month)) return null;
        return new DateTime(year, month, day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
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
            if (lights.TryGetProperty("write_profile", out var wp) && wp.ValueKind == JsonValueKind.Object)
                return WriteKeyboardProfile(wp);
            if (keyboard.Kind == "keys" && (lights.TryGetProperty("profile", out _) || lights.TryGetProperty("reset_profile", out _)))
            {
                StopScreenIfRunning();
                lock (screenSync) screenWantedAt = 0;
            }
            if (keyboard.Set(lights, config.ZonePresets) is { } zonePresets)
            {
                var next = config.Clone();
                next.ZonePresets = zonePresets;
                Commit(next, "The keyboard backlight was set");
            }
            if (keyboard.Kind == "keys" && (lights.TryGetProperty("profile", out _) || lights.TryGetProperty("reset_profile", out _)))
                RefreshScreenWantedNow();
            log.Write("Laptop: the keyboard backlight was set.");
            return ("applied", null);
        }
        return SetConfig(r);
    }

    private (string, string) SetFeature(LaptopFeature feature, string value)
    {
        if (feature.Id == "fn_lock") { fnHeld = false; fnHoldDue = 0; } // the choice made by hand stands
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
        if (Flag(r, "ai_mode") is bool aiOn)
        {
            next.AiMode = aiOn;
            aiMode ??= new AiMode(io);
            aiMode.Apply(aiOn, null, ReadMode(), Power().Source, updateGame: false);
        }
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
        next.Normalize(LenovoLimits.PlatformFanMinimum(has));
        bool keepOn = next.KeepPreset && !config.KeepPreset, windowsOn = next.WindowsMode && (!config.WindowsMode || !next.Windows.SequenceEqual(config.Windows)), ruleOn = next.SourceRule && !config.SourceRule;
        // Turning the rule on does not change the mode by itself: it acts from the next change of the power source. Read before
        // anything is kept, so a firmware that does not answer leaves the settings as they were.
        if (ruleOn) { string s = Source(); if (s != "unknown") next.LastSource = s; }
        bool wasAuto = Automatic;
        Commit(next);
        if (!wasAuto) lastLine = host.SystemPower().Line;
        if (!config.SourceRule) deferredSource = null;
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
                int[] minTable = LenovoLimits.PlatformFanMinimum(has);
                if (wanted.FanTable != null && !Cooler.LaptopFollow.Valid(wanted.FanTable, minTable)) throw new LaptopException("A fan table is ten levels from the platform's lowest to 10.");
                var known = limits.Read().ToDictionary(l => l.Id);
                wanted.Values = (wanted.Values ?? new()).Where(v => known.ContainsKey(v.Key)).ToDictionary(v => v.Key, v => known[v.Key].Fit(v.Value));
                LaptopConfig.Clean(wanted, minTable);
                var next = config.Clone();
                int at = next.Presets.FindIndex(x => x.Id == wanted.Id);
                if (at < 0 && next.Presets.Count >= LaptopConfig.MaxPresets) throw new LaptopException($"There is room for {LaptopConfig.MaxPresets} presets.");
                if (at < 0) { next.Presets.Add(wanted); next.Active = wanted.Id; } else next.Presets[at] = wanted;
                Commit(next);
                if (applied?.Id == wanted.Id) applied = ("", applied.Value.Failed, applied.Value.Unverified); // what is in the firmware is its earlier version
                return ("saved", null);
            case "delete":
                var delTarget = Find();
                var afterDel = config.Clone();
                afterDel.Presets.RemoveAll(p => p.Id == delTarget.Id);
                afterDel.Normalize(LenovoLimits.PlatformFanMinimum(has));
                Commit(afterDel);
                return ("saved", null);
            case "choose":
                var chooseTarget = Find();
                if (Text(r, "revision") is string chooseRev && !string.Equals(chooseRev, chooseTarget.Revision(), StringComparison.OrdinalIgnoreCase))
                    throw new LaptopException("The preset changed since; look at it again.");
                bool? wantWrite = Flag(r, "write");
                bool willWrite = config.KeepPreset && ModeNow() == "custom" && Holder() == null && applied?.Id != chooseTarget.Id;
                if (wantWrite == false && willWrite)
                    throw new LaptopException("The laptop is in Custom mode now, so this would also write the preset; confirm again.");
                if (wantWrite == true && !willWrite)
                {
                    if (Holder() is string h) throw new LaptopException($"{h} is running and writes its own preset. Close it first.");
                    if (ModeNow() != "custom") throw new LaptopException("The laptop is not in Custom mode.");
                }
                var afterChoose = config.Clone();
                afterChoose.Active = chooseTarget.Id;
                Commit(afterChoose);
                return willWrite ? ApplyActive() : ("saved", null);
            case "apply":
                var applyTarget = id != null ? Find() : config.ActivePreset ?? throw new LaptopException("There is no preset to apply.");
                if (Text(r, "revision") is string applyRev && !string.Equals(applyRev, applyTarget.Revision(), StringComparison.OrdinalIgnoreCase))
                    throw new LaptopException("The preset changed since; look at it again.");
                if (Holder() is string holder) throw new LaptopException($"{holder} is running and writes its own preset. Close it first.");
                if (ModeNow() != "custom") throw new LaptopException("The laptop is not in Custom mode.");
                if (id != null && config.Active != applyTarget.Id)
                {
                    var afterApplyChoose = config.Clone();
                    afterApplyChoose.Active = applyTarget.Id;
                    Commit(afterApplyChoose);
                }
                return ApplyActive();
            case "import":
                int[] importMin = LenovoLimits.PlatformFanMinimum(has);
                var found = LaptopConfig.FromToolkit(Text(r, "text") ?? "", importMin);
                var allowed = limits.Read().ToDictionary(l => l.Id);
                var afterImport = config.Clone();
                if (afterImport.Presets.Count >= LaptopConfig.MaxPresets) throw new LaptopException($"There is room for {LaptopConfig.MaxPresets} presets.");
                var report = new List<string>();
                foreach (var item in found)
                {
                    var preset = item.Preset;
                    if (afterImport.Presets.Count >= LaptopConfig.MaxPresets)
                    {
                        report.Add($"{preset.Name}: skipped (no free place)");
                        continue;
                    }
                    var dropped = preset.Values.Keys.Where(k => !allowed.ContainsKey(k)).ToList();
                    var fitted = new Dictionary<string, int>();
                    var outOfRange = new List<string>();
                    foreach (var (k, v) in preset.Values)
                    {
                        if (!allowed.TryGetValue(k, out var lim)) continue;
                        bool valid = lim.Steps.Length > 0 ? lim.Steps.Contains(v) : v >= lim.Min && v <= lim.Max;
                        if (!valid)
                        {
                            outOfRange.Add($"{k}={v} (allowed {lim.Min}..{lim.Max})");
                            continue;
                        }
                        fitted[k] = lim.Fit(v);
                    }
                    preset.Values = fitted;
                    if (dropped.Count > 0) item.Notes.Add("left out: " + string.Join(", ", dropped));
                    if (outOfRange.Count > 0) item.Notes.Add("out of range, not applied: " + string.Join(", ", outOfRange));
                    preset.Name = Unique(afterImport.Presets, preset.Name);
                    afterImport.Presets.Add(preset);
                    report.Add(item.Notes.Count == 0 ? $"{preset.Name}: imported" : $"{preset.Name}: imported ({string.Join("; ", item.Notes)})");
                }
                afterImport.Normalize(importMin);
                Commit(afterImport);
                return ("saved", string.Join("\n", report));
            default: throw new LaptopException("action is save, delete, choose, apply, import or defaults.");
        }
    }

    private (string, string) ApplyActive()
    {
        Apply(config.ActivePreset);
        return (applied?.Failed.Length > 0 ? "failed" : "applied", lastError);
    }

    private static string Unique(List<LaptopPreset> presets, string name)
    {
        string wanted = name;
        for (int n = 2; presets.Any(p => p.Name == wanted); n++) wanted = $"{name} {n}";
        return wanted;
    }
}
