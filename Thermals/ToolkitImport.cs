// MOVE-02 (docs/TOOLKIT.md): takes over Lenovo Legion Toolkit's settings. Its files are only read. Formats after
// https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b: LenovoLegionToolkit.Lib/Settings/*.cs,
// LenovoLegionToolkit.Lib.Macro/Utils/MacroSettings.cs, LenovoLegionToolkit.Lib.Automation/Utils/AutomationSettings.cs.
using System.Globalization;
using System.IO;
using System.Text.Json;
using FileExplorer.Automations;
using FileExplorer.Macros;
using FileExplorer.Notices;
using FileExplorer.Overlay;

namespace FileExplorer.Thermals;

internal static class ToolkitImport
{
    /// What was found: how many, or why it cannot be read (then it is not offered).
    internal sealed record Part(string Id, string Name, string Found, bool Readable = true);

    const long MaxBytes = 32 << 20;
    static string Folder => AutomationImport.Folder;
    static string PathOf(string file) => Folder is { } f ? Path.Combine(f, file) : null;

    /// In the order they are taken: the automations find the presets by name, the special keys find the automations.
    static readonly (string Id, string Name, string File, Func<JsonElement, int> Count, string Unit)[] Kinds =
    [
        ("presets", "Custom presets", "godmode.json", r => Members(r, "Presets").Length, "preset"),
        ("automations", "Automations", "automation.json", r => Items(r, "Pipelines").Length, "automation"),
        ("keys", "Special keys", "special_key.json", r => CustomKeys(r).Length, "key"),
        ("macros", "Macros", "macro.json", r => Members(r, "Sequences").Count(s => Items(s.Value, "Events").Length > 0), "macro"),
        ("display", "On-screen display", "osd.json", _ => 1, null),
        ("notices", "Notices", "notification_settings.json", _ => 1, null),
        ("zones", "Four-zone keyboard lights", "rgb_keyboard.json", _ => 1, null),
        ("keyboard", "Keyboard layout and screen colours", "spectrum_keyboard.json", _ => 1, null),
        ("rates", "Refresh rates left out of Fn+R", "settings.json", r => Items(r, "ExcludedRefreshRates").Length, "rate"),
        ("updates", "Hidden Lenovo updates", "package_downloader.json", r => Items(r, "HiddenPackages").Length, "update"),
    ];

    internal static bool Present => Folder is { } f && Kinds.Any(k => File.Exists(Path.Combine(f, k.File)));

    internal static Part[] Find()
    {
        var parts = new List<Part>();
        foreach (var k in Kinds)
        {
            if (PathOf(k.File) is not { } path || !File.Exists(path)) continue;
            try
            {
                using var file = Open(k.File);
                int n = k.Count(file.RootElement);
                if (n > 0) parts.Add(new(k.Id, k.Name, k.Unit == null ? "" : $"{n} {k.Unit}{(n == 1 ? "" : "s")}"));
            }
            catch (Exception ex) when (Unreadable(ex)) { parts.Add(new(k.Id, k.Name, "could not be read", Readable: false)); }
        }
        return [.. parts];
    }

    /// One line for each part, then what Pathweft does not take over. A part that fails is named and the others go on.
    internal static async Task<string[]> TakeAsync(IReadOnlyCollection<string> chosen, CancellationToken cancel)
    {
        var lines = new List<string>();
        Dictionary<string, string> automations = null;
        foreach (var k in Kinds.Where(k => chosen.Contains(k.Id)))
            try
            {
                using var file = Open(k.File);
                var r = file.RootElement;
                lines.Add(k.Name + ": " + (k.Id switch
                {
                    "presets" => await PresetsAsync(cancel),
                    "automations" => Automation(out automations),
                    "keys" => Keys(r, automations),
                    "macros" => Macro(r),
                    "display" => Display(r),
                    "notices" => Notice(r),
                    "zones" => await ZonesAsync(cancel),
                    "keyboard" => Keyboard(r),
                    "rates" => Rates(r),
                    _ => Updates(r),
                }));
            }
            catch (Exception ex) when (Unreadable(ex)) { lines.Add($"{k.Name}: not imported. {ex.Message}"); }
        lines.AddRange(Remaining());
        return [.. lines];
    }

    static bool Unreadable(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or ArgumentException or OverflowException;

    static JsonDocument Open(string file)
    {
        string path = PathOf(file);
        if (new FileInfo(path).Length > MaxBytes) throw new IOException("The toolkit's file is too large.");
        var document = JsonDocument.Parse(File.ReadAllText(path), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
        document.Dispose();
        throw new InvalidOperationException("The toolkit's file has another form than expected.");
    }

    // --- the toolkit's JSON: enums by name, a missing or odd value is the default ---

    static JsonElement? Get(JsonElement e, string name, JsonValueKind kind) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == kind ? v : null;
    static JsonElement[] Items(JsonElement e, string name) => Get(e, name, JsonValueKind.Array) is { } a ? [.. a.EnumerateArray()] : Get(Get(e, name, JsonValueKind.Object) ?? default, "$values", JsonValueKind.Array) is { } typed ? [.. typed.EnumerateArray()] : [];
    static JsonProperty[] Members(JsonElement e, string name) => Get(e, name, JsonValueKind.Object) is { } o ? [.. o.EnumerateObject().Where(p => p.Name != "$type")] : [];
    static string Text(JsonElement e, string name) => Get(e, name, JsonValueKind.String)?.GetString();
    static double? Number(JsonElement e, string name) => Get(e, name, JsonValueKind.Number)?.GetDouble();
    static int Whole(JsonElement e, string name, int fallback) => Number(e, name) is { } n && Math.Abs(n) < int.MaxValue ? (int)Math.Round(n) : fallback;
    static bool Flag(JsonElement e, string name, bool fallback = false) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.True || v.ValueKind != JsonValueKind.False && fallback : fallback;
    static string Many(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

    // --- each part ---

    static async Task<string> PresetsAsync(CancellationToken cancel)
    {
        var answer = await LaptopClient.PresetAsync(new { action = "import", text = File.ReadAllText(PathOf("godmode.json")) }, cancel);
        if (answer == null) throw new IOException(LaptopClient.Pipe.LastError ?? "The hardware service is not running.");
        if (!answer.Done) throw new IOException(answer.Message ?? "The hardware service refused them.");
        await AutomationDevices.RefreshAsync(cancel); // the automations look the presets up by name
        return (answer.Message ?? "imported").Replace("\n", "; ");
    }

    static string Automation(out Dictionary<string, string> ids)
    {
        var (found, without) = AutomationImport.Read(PathOf("automation.json"), out ids);
        var contents = AutomationStore.Read();
        // Imported before: the one that is there is kept, so a second import adds nothing.
        var add = new List<AutomationItem>();
        foreach (var item in found)
        {
            if (contents.Items.FirstOrDefault(i => i.Name == item.Name && Shape(i) == Shape(item)) is not { } same) { add.Add(item); continue; }
            foreach (string theirs in ids.Where(x => x.Value == item.Id).Select(x => x.Key).ToArray()) ids[theirs] = same.Id;
        }
        var kept = found.Where(f => !add.Contains(f)).Select(f => f.Id).ToHashSet();
        if (add.Count > 0)
        {
            // A step that runs one of those already here points to that one.
            var now = found.Where(f => kept.Contains(f.Id)).ToDictionary(f => f.Id, f => contents.Items.First(i => i.Name == f.Name && Shape(i) == Shape(f)).Id);
            AutomationStore.Write(contents with { Items = [.. contents.Items, .. add.Select(a => a with { Steps = [.. a.Steps.Select(s => s.Kind == "automation.run" && s["automation"] is { } to && now.TryGetValue(to, out string own) ? s with { Options = new() { ["automation"] = own } } : s)] })] });
        }
        return Many(add.Count, "automation") + " added, switched off" + (kept.Count > 0 ? $", {kept.Count} already here" : "") + (without.Length > 0 ? ". Left out, because Pathweft has nothing like it: " + string.Join(", ", without) : "");

        static string Shape(AutomationItem i) => string.Join(";", i.Events.Concat(i.Steps).Select(p => p.Kind + (p.Kind == "automation.run" || p.Options == null ? "" : "(" + string.Join(",", p.Options.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => o.Key + "=" + o.Value)) + ")")));
    }

    static JsonProperty[] CustomKeys(JsonElement r) => [.. Members(r, "KeyModes").Where(m => m.Value.ValueKind == JsonValueKind.String ? m.Value.GetString() == "Custom" : m.Value.ValueKind == JsonValueKind.Number && m.Value.GetInt32() == 1)];

    static string Keys(JsonElement r, Dictionary<string, string> ids)
    {
        if (ids == null && File.Exists(PathOf("automation.json"))) ids = KnownAutomations();
        ids ??= [];
        var store = SpecialKeyStore.Read();
        var keys = store.Keys.ToList();
        var left = new List<string>();
        int added = 0;
        foreach (var m in CustomKeys(r))
        {
            // From 0x10000 to 0x3FFFF the toolkit numbers keys of other drivers, which do not come from the firmware's event.
            if (!int.TryParse(m.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out int key) || key is >= 0x10000 and < 0x40000) { left.Add($"the key #{m.Name}, which another driver reports"); continue; }
            string name = SpecialKeys.KeyName(key);
            if (keys.Any(k => k.Key == key && (!string.IsNullOrEmpty(k.Single) || !string.IsNullOrEmpty(k.Double)))) { left.Add(name + ", which has a choice in Pathweft already"); continue; }
            string Action(string list, string press)
            {
                var actions = Items(Get(r, list, JsonValueKind.Object) ?? default, m.Name);
                if (actions.Length == 0) return "none";
                if (actions.Length > 1) left.Add($"the further actions of {press} of {name}");
                if (actions[0].ValueKind == JsonValueKind.String && ids.TryGetValue(actions[0].GetString(), out string ours)) return "automation:" + ours;
                left.Add($"the action of {press} of {name}");
                return "none";
            }
            var binding = new SpecialKeyBinding(key, Action("KeySinglePressActions", "one press"), Action("KeyDoublePressActions", "two presses"));
            keys.RemoveAll(k => k.Key == key);
            keys.Add(binding);
            added++;
        }
        if (added > 0) SpecialKeyStore.Write(new(false, [.. keys]));
        return Many(added, "key") + " added" + (added > 0 ? "; the Special keys switch is off" : "") + Left(left);
    }

    /// Automations imported earlier, found again by their name.
    static Dictionary<string, string> KnownAutomations()
    {
        var (found, _) = AutomationImport.Read(PathOf("automation.json"), out var ids);
        var here = AutomationStore.Read().Items;
        return ids.Select(x => (Theirs: x.Key, Ours: here.FirstOrDefault(i => i.Name == found.First(f => f.Id == x.Value).Name)?.Id)).Where(x => x.Ours != null).ToDictionary(x => x.Theirs, x => x.Ours, StringComparer.OrdinalIgnoreCase);
    }

    static string Macro(JsonElement r)
    {
        var data = MacroStore.Read();
        var left = new List<string>();
        int added = 0;
        foreach (var s in Members(r, "Sequences"))
        {
            var events = Items(s.Value, "Events");
            if (events.Length == 0) continue;
            string[] at = s.Name.Split(',');
            if (at.Length != 2 || at[0].Trim() != "Keyboard" || !int.TryParse(at[1], out int vk) || vk is < 0x60 or > 0x69) { left.Add("a macro on another key than the numpad's digits"); continue; }
            int digit = vk - 0x60;
            if (MacroStore.ForDigit(data, digit).Steps.Length > 0) { left.Add($"{digit}, which has a macro in Pathweft already"); continue; }
            var steps = events.Select(StepOf).ToArray();
            if (steps.Any(x => x == null)) left.Add($"steps of {digit} that Pathweft does not know");
            steps = [.. steps.Where(x => x != null)];
            if (steps.Length > MacroStep.MaxSteps) left.Add($"what {digit} does after {MacroStep.MaxSteps:N0} steps");
            if (steps.Length == 0) continue;
            data = MacroStore.WithSequence(data, new(digit, steps, Whole(s.Value, "RepeatCount", 1), Flag(s.Value, "IgnoreDelays"), Flag(s.Value, "InterruptOnOtherKey")));
            added++;
        }
        if (added > 0) MacroStore.Write(data with { On = false });
        return Many(added, "macro") + " added" + (added > 0 ? "; the Macros switch is off" : "") + Left(left);
    }

    /// The toolkit keeps a key's number only. These are the ones whose arrow-block or right-hand key needs the extended flag.
    static bool Extended(uint vk) => vk is >= 0x21 and <= 0x28 or 0x2D or 0x2E or 0x5B or 0x5C or 0x5D or 0x6F or 0x90 or 0xA3 or 0xA5;

    static MacroStep StepOf(JsonElement e)
    {
        string source = Text(e, "Source"), direction = Text(e, "Direction");
        int delay = TimeSpan.TryParse(Text(e, "Delay"), CultureInfo.InvariantCulture, out var t) ? (int)Math.Clamp(t.TotalMilliseconds, 0, MacroStep.MaxDelayMs) : 0;
        uint key = Number(e, "Key") is { } n and >= 0 and <= uint.MaxValue ? (uint)n : 0;
        if (source == "Keyboard") return key is > 0 and < 256 && direction is "Down" or "Up" && key is > 0 and < 256 ? new(direction == "Down" ? MacroEventKind.KeyDown : MacroEventKind.KeyUp, delay, key, Extended: Extended(key)) : null;
        if (source != "Mouse") return null;
        switch (direction)
        {
            case "Down" or "Up":
                int button = key switch { 1 or 2 or 3 => (int)key, 0x10000 => 4, 0x20000 => 5, _ => 0 };
                return button == 0 ? null : new(direction == "Down" ? MacroEventKind.MouseDown : MacroEventKind.MouseUp, delay, Button: button);
            case "Wheel": return new(MacroEventKind.MouseWheel, delay, Delta: unchecked((int)key));
            case "HorizontalWheel": return new(MacroEventKind.MouseHWheel, delay, Delta: unchecked((int)key));
            case "Move":
                // System.Drawing.Point is written as "x, y".
                string[] xy = (Text(e, "Point") ?? "").Split(',');
                return xy.Length == 2 && int.TryParse(xy[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) && int.TryParse(xy[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) ? new(MacroEventKind.MouseMove, delay, X: x, Y: y) : null;
            default: return null;
        }
    }

    static readonly Dictionary<string, string> DisplayValues = new()
    {
        ["Fps"] = "fps", ["LowFps"] = "fps.low", ["FrameTime"] = "fps.ms", ["CpuFrequency"] = "cpu.clock", ["CpuPCoreFrequency"] = "cpu.pclock", ["CpuECoreFrequency"] = "cpu.eclock",
        ["CpuUtilization"] = "cpu.load", ["CpuTemperature"] = "cpu.temp", ["CpuPower"] = "cpu.power", ["CpuVoltage"] = "cpu.voltage", ["CpuFan"] = "fan.cpu",
        ["GpuFrequency"] = "gpu.clock", ["GpuUtilization"] = "gpu.load", ["GpuTemperature"] = "gpu.temp", ["GpuVramUtilization"] = "gpu.memload", ["GpuVramTemperature"] = "gpu.memtemp", ["GpuPower"] = "gpu.power", ["GpuFan"] = "fan.gpu",
        ["MemoryUtilization"] = "ram.load", ["MemoryTemperature"] = "ram.temp", ["Disk1Temperature"] = "disk.temp", ["Disk2Temperature"] = "disk.temp", ["MotherboardTemperature"] = "board.temp",
    };

    static bool Has(JsonElement r, string name) => r.ValueKind == JsonValueKind.Object && r.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null;

    static string Display(JsonElement r)
    {
        var left = new List<string>();
        string[] items = [.. Items(r, "Items").Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()).Select(i => { if (DisplayValues.TryGetValue(i, out string ours)) return ours; left.Add("the value " + i); return null; }).Where(i => i != null).Distinct()];
        OsdSettings.Update(c => c with
        {
            Style = Number(r, "SelectedStyleIndex") is { } style ? style == 1 ? "bar" : "panel" : c.Style,
            Items = items.Length > 0 ? items : c.Items,
            RefreshMs = Number(r, "OsdRefreshInterval") is { } s and > 0 and < 60 ? (int)(s * 1000) : c.RefreshMs,
            Opacity = Number(r, "BackgroundOpacity") ?? c.Opacity,
            FontSize = Whole(r, "FontSize", c.FontSize),
            Locked = Has(r, "IsLocked") ? Flag(r, "IsLocked") : c.Locked,
            CpuWarn = Whole(r, "TempThresholdWarning", c.CpuWarn), GpuWarn = Whole(r, "TempThresholdWarning", c.GpuWarn),
            CpuHot = Whole(r, "TempThresholdCritical", c.CpuHot), GpuHot = Whole(r, "TempThresholdCritical", c.GpuHot),
            NormalColor = Text(r, "ValueColor") ?? c.NormalColor, WarnColor = Text(r, "WarningColor") ?? c.WarnColor, HotColor = Text(r, "CriticalColor") ?? c.HotColor,
        });
        left.Add("its place on the screen, the limits for usage and frames, and the colours of labels and background");
        return "values, style, size, limits and colours taken over" + Left(left);
    }

    static readonly (string Theirs, string Ours, bool Usual)[] NoticeKinds =
    [
        ("CapsLock", "caps_lock", true), ("NumLock", "num_lock", true), ("FnLock", "fn_lock", true), ("TouchpadLock", "touchpad", true), ("KeyboardBacklight", "keyboard_light", true), ("CameraLock", "camera", true),
        ("AirplaneMode", "airplane_mode", true), ("Microphone", "microphone", true), ("PowerMode", "power_mode", true), ("RefreshRate", "refresh_rate", true), ("ACAdapter", "power_adapter", false), ("SmartKey", "special_keys", false), ("AutomationNotification", "automations", true),
    ];

    static string Notice(JsonElement r)
    {
        var now = NoticeSettings.Read();
        var kinds = now.Kinds == null ? [] : new Dictionary<string, bool>(now.Kinds);
        var theirs = Get(r, "Notifications", JsonValueKind.Object) ?? default;
        foreach (var (name, ours, usual) in NoticeKinds) if (Has(theirs, name)) kinds[ours] = Flag(theirs, name, usual);
        NoticeSettings.Write(now with
        {
            Kinds = kinds,
            Position = Enum.TryParse<NoticePosition>(Text(r, "NotificationPosition"), out var at) && Enum.IsDefined(at) ? at : now.Position,
            DurationSeconds = Text(r, "NotificationDuration") switch { null => now.DurationSeconds, "Long" => 3, _ => 1 }, // half a second, one, and two and a half
            Display = Flag(r, "NotificationOnAllScreens") ? NoticeDisplay.All : now.Display,
            ShowOverFullscreen = Has(r, "NotificationAlwaysOnTop") ? Flag(r, "NotificationAlwaysOnTop") : now.ShowOverFullscreen,
        });
        var left = new List<string>();
        if (new[] { "IconOverrides", "ColorOverrides", "TextColorOverrides", "PositionOverrides", "DurationOverrides" }.Any(o => Members(theirs, o).Length > 0)) left.Add("an own icon, colour, place or time for one kind");
        return "kinds, place, time and display taken over" + (now.On ? "" : "; the Notices switch is off") + Left(left);
    }

    static async Task<string> ZonesAsync(CancellationToken cancel)
    {
        var answer = await LaptopClient.SetAsync(new { keyboard = new { import = File.ReadAllText(PathOf("rgb_keyboard.json")) } }, cancel);
        if (answer == null) throw new IOException(LaptopClient.Pipe.LastError ?? "The hardware service is not running.");
        return answer.Done ? "the four presets taken over" : throw new IOException(answer.Message ?? "This laptop has no four-zone keyboard.");
    }

    static string Keyboard(JsonElement r)
    {
        var set = new List<(string, string)>();
        string layout = Text(r, "KeyboardLayout")?.ToLowerInvariant();
        if (layout is "ansi" or "iso" or "jis") set.Add((ThermalsSettings.KeyLayoutKey, layout));
        foreach (var (theirs, ours) in new[] { ("Floor", ThermalsSettings.BoostFloorKey), ("Target", ThermalsSettings.BoostTargetKey), ("White", ThermalsSettings.BoostWhiteKey), ("BrightnessFactor", ThermalsSettings.BoostBrightKey) })
            if (Number(r, "AuroraVantageColorBoost" + theirs) is { } n and >= 0 and <= 255) set.Add((ours, ((int)n).ToString(CultureInfo.InvariantCulture)));
        ThermalsSettings.Set([.. set]);
        return set.Count > 0 ? "taken over" : "nothing to take over";
    }

    static string Rates(JsonElement r)
    {
        var (have, dynamic) = DisplayActions.LoadExcludedRates();
        var theirs = Items(r, "ExcludedRefreshRates");
        foreach (var x in theirs) if (Flag(x, "IsDynamic")) dynamic = true; else if (Whole(x, "Frequency", 0) is > 1 and var hz) have.Add(hz);
        return DisplayActions.SetExcludedRates(have, dynamic) ? Many(theirs.Length, "rate") + " left out" : throw new InvalidOperationException("No refresh rate of the built-in display would remain, or it was not found.");
    }

    static string Updates(JsonElement r)
    {
        var settings = LenovoUpdatesSettings.Load();
        int before = settings.Hidden.Count;
        foreach (var id in Items(r, "HiddenPackages")) if (id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 } text) settings.Hidden.Add(LenovoUpdatesSettings.EveryVersion(text));
        settings.Save();
        return Many(settings.Hidden.Count - before, "update") + " hidden";
    }

    static string Left(List<string> what) => what.Count == 0 ? "" : ". Left out: " + string.Join(", ", what.Distinct());

    // --- what is on in the toolkit and stays off here, and what has no counterpart ---

    static IEnumerable<string> Remaining()
    {
        var turnOn = new List<string>(); var without = new List<string>();
        void In(string file, Action<JsonElement> look)
        {
            try { if (PathOf(file) is { } path && File.Exists(path)) using (var d = Open(file)) look(d.RootElement); }
            catch (Exception ex) when (Unreadable(ex)) { }
        }
        In("settings.json", r =>
        {
            if (Flag(r, "KeepDgpuAwake")) turnOn.Add("Keep the graphics card awake");
            if (Flag(r, "SynchronizeBrightnessToAllPowerPlans")) turnOn.Add("One brightness for all power plans");
            if (Text(r, "SmartFnLockFlags") is { } hold && hold != "None") turnOn.Add("Release Fn lock while held");
            if (Text(r, "PowerModeMappingMode") == "WindowsPowerMode") turnOn.Add("Windows' power mode with each laptop mode");
            if (Text(r, "PowerModeMappingMode") == "WindowsPowerPlan") without.Add("a Windows power plan for each mode");
            if (Items(r, "ExcludedProcesses").Length + Items(r, "IncludedProcesses").Length > 0) without.Add("the own lists of games");
            if (Text(r, "BackGroundImageFilePath") is { Length: > 0 }) without.Add("the toolkit window's background picture");
        });
        In("balancemode.json", r => { if (Flag(r, "AIModeEnabled")) turnOn.Add("Balance with games"); });
        In("integrations.json", r => { if (Flag(r, "HWiNFO")) turnOn.Add("HWiNFO"); if (Flag(r, "CLI")) turnOn.Add("Command line (Settings, Automation)"); });
        In("osd.json", r => { if (Flag(r, "ShowOsd")) turnOn.Add("On-screen display"); });
        In("gpu_oc.json", r => { if (Flag(r, "Enabled")) without.Add("graphics overclocking"); });
        if (turnOn.Count > 0) yield return "On in the toolkit, yours to turn on here: " + string.Join(", ", turnOn);
        if (without.Count > 0) yield return "Not taken over: " + string.Join(", ", without);
    }
}
