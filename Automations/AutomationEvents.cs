using System.Globalization;
using FileExplorer.Thermals;

namespace FileExplorer.Automations;

// After Lenovo Legion Toolkit's LenovoLegionToolkit.Lib.Automation/Pipeline/Triggers (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).

internal static class AutomationEvents
{
    static readonly Func<bool> Always = () => true;
    static readonly Func<bool> HasBattery = () => WindowEventSource.QueryPowerStatus().HasBattery;
    static readonly Func<bool> HasLid = () => WindowEventSource.HasLidSwitch();
    static readonly Func<bool> HasWifi = () => WifiEventSource.IsAvailable();
    static readonly Func<bool> HasLaptop = () => LaptopEventSource.IsAvailable();
    static readonly Func<bool> HasLocation = () => TimeEventSource.HasLocation();

    static readonly (string Id, string Name)[] RangeEdges = [("entered", "Entered"), ("left", "Left")];

    internal static readonly AutomationEventKind[] Kinds =
    [
        // Power
        new("power.adapter", "Power", "Power adapter connected", [], Always, _ => "Power adapter connected"),
        new("power.battery", "Power", "Power adapter disconnected", [], HasBattery, _ => "Power adapter disconnected"),
        new("power.weak_charger", "Power", "Weak charger connected", [], HasLaptop, _ => "Weak charger connected"),
        new("power.battery_below", "Power", "Battery at or below",
            [new("percent", "Battery level", AutomationInput.Number, Fallback: "20", Min: 1, Max: 100, Unit: "%")],
            HasBattery, p => $"Battery at or below {p.Number("percent", 20)}%"),
        new("power.battery_above", "Power", "Battery at or above",
            [new("percent", "Battery level", AutomationInput.Number, Fallback: "80", Min: 1, Max: 100, Unit: "%")],
            HasBattery, p => $"Battery at or above {p.Number("percent", 80)}%"),

        // Laptop (PC-16: offer only events and values this PC can have)
        new("laptop.mode", "Laptop", "Power mode changed",
            [new("mode", "Power mode", AutomationInput.Choice, LaptopEventSource.ModeChoices, "balance")],
            LaptopEventSource.HasModes, p => $"Power mode is {LaptopClient.ModeName(p["mode"] ?? "balance")}"),
        new("laptop.preset", "Laptop", "Custom preset changed",
            [new("preset", "Preset", AutomationInput.Choice, LaptopEventSource.PresetChoices)],
            LaptopEventSource.HasPresets, p => $"Custom preset is {LaptopEventSource.PresetName(p["preset"])}"),
        new("laptop.graphics", "Laptop", "Graphics mode changed",
            [new("mode", "Graphics mode", AutomationInput.Choice, LaptopEventSource.GraphicsChoices, "hybrid")],
            LaptopEventSource.HasGraphics, p => $"Graphics mode is {LaptopClient.StateName("graphics", p["mode"] ?? "hybrid")}"),

        // Programs
        new("game.started", "Programs", "A game started",
            [
                new("include", "Also treat as games", AutomationInput.Programs),
                new("exclude", "Ignore these programs", AutomationInput.Programs),
            ],
            Always, _ => "A game started"),
        new("game.stopped", "Programs", "The last game stopped",
            [
                new("include", "Also treat as games", AutomationInput.Programs),
                new("exclude", "Ignore these programs", AutomationInput.Programs),
            ],
            Always, _ => "The last game stopped"),
        new("program.started", "Programs", "A chosen program started",
            [new("programs", "Programs", AutomationInput.Programs)],
            Always, p => ProgramsText("Started", p)),
        new("program.stopped", "Programs", "The last chosen program stopped",
            [new("programs", "Programs", AutomationInput.Programs)],
            Always, p => ProgramsText("All stopped", p)),

        // Session
        new("session.signin", "Session", "Sign-in", [], Always, _ => "Sign-in"),
        new("session.resume", "Session", "Resumed from sleep", [], Always, _ => "Resumed from sleep"),
        new("session.lock", "Session", "Session locked", [], Always, _ => "Session locked"),
        new("session.unlock", "Session", "Session unlocked", [], Always, _ => "Session unlocked"),
        new("idle", "Session", "No input for a while",
            [new("minutes", "Idle time", AutomationInput.Number, Fallback: "5", Min: 1, Max: 1440, Unit: "min")],
            Always, p => $"No input for {p.Number("minutes", 5)} min"),
        new("idle.active", "Session", "Input again after idle",
            [new("minutes", "Idle time", AutomationInput.Number, Fallback: "5", Min: 1, Max: 1440, Unit: "min")],
            Always, p => $"Input again after {p.Number("minutes", 5)} min idle"),

        // Displays
        new("display.lid_closed", "Displays", "Lid closed", [], HasLid, _ => "Lid closed"),
        new("display.lid_opened", "Displays", "Lid opened", [], HasLid, _ => "Lid opened"),
        new("display.off", "Displays", "Display turned off", [], Always, _ => "Display turned off"),
        new("display.on", "Displays", "Display turned on", [], Always, _ => "Display turned on"),
        new("display.external_connected", "Displays", "External display connected", [], Always, _ => "External display connected"),
        new("display.external_disconnected", "Displays", "External display disconnected", [], Always, _ => "External display disconnected"),
        new("display.hdr_on", "Displays", "HDR turned on", [], Always, _ => "HDR turned on"),
        new("display.hdr_off", "Displays", "HDR turned off", [], Always, _ => "HDR turned off"),

        // Devices
        new("device.connected", "Devices", "Device connected",
            [new("device", "Device", AutomationInput.Device)],
            Always, p => DeviceText("Connected", p)),
        new("device.disconnected", "Devices", "Device disconnected",
            [new("device", "Device", AutomationInput.Device)],
            Always, p => DeviceText("Disconnected", p)),

        // Wi-Fi
        new("wifi.connected", "Wi-Fi", "Wi-Fi connected",
            [new("networks", "Networks (leave empty for any)", AutomationInput.Networks)],
            HasWifi, WifiConnectedText),
        new("wifi.disconnected", "Wi-Fi", "Wi-Fi disconnected", [], HasWifi, _ => "Wi-Fi disconnected"),

        // Time
        new("time.at", "Time", "At a time",
            [
                new("time", "Time", AutomationInput.Time, Fallback: "09:00"),
                new("days", "Days", AutomationInput.Days),
            ],
            Always, TimeAtText),
        new("time.range", "Time", "Time range",
            [
                new("edge", "When", AutomationInput.Choice, () => RangeEdges, "entered"),
                new("start", "From", AutomationInput.Time, Fallback: "22:00"),
                new("end", "To", AutomationInput.Time, Fallback: "07:00"),
                new("days", "Days", AutomationInput.Days),
            ],
            Always, TimeRangeText),
        new("time.sunrise", "Time", "At sunrise",
            [new("days", "Days", AutomationInput.Days)],
            HasLocation, p => DaysSuffix("At sunrise", p)),
        new("time.sunset", "Time", "At sunset",
            [new("days", "Days", AutomationInput.Days)],
            HasLocation, p => DaysSuffix("At sunset", p)),
        new("time.every", "Time", "Every so many minutes",
            [new("minutes", "Interval", AutomationInput.Number, Fallback: "30", Min: 1, Max: 1440, Unit: "min")],
            Always, p => $"Every {p.Number("minutes", 30)} min"),
    ];

    internal static AutomationEventKind Of(string id) => Kinds.FirstOrDefault(k => k.Id == id);

    internal static IAutomationSource[] CreateSources() =>
    [
        new WindowEventSource(),
        new ProcessEventSource(),
        new WifiEventSource(),
        new TimeEventSource(),
        new IdleEventSource(),
        new LaptopEventSource(),
    ];

    static string ProgramsText(string verb, AutomationPart part)
    {
        var list = part.List("programs");
        return list.Length == 0 ? $"{verb}: no programs chosen" : $"{verb}: {string.Join(", ", list)}";
    }

    static string DeviceText(string verb, AutomationPart part)
    {
        var name = part["name"] ?? part["device"];
        return string.IsNullOrWhiteSpace(name) ? $"{verb}: any device" : $"{verb}: {name}";
    }

    static string WifiConnectedText(AutomationPart part)
    {
        var nets = part.List("networks");
        return nets.Length == 0 ? "Wi-Fi connected to any network" : $"Wi-Fi connected to {string.Join(", ", nets)}";
    }

    static string TimeAtText(AutomationPart part)
    {
        string t = part["time"] ?? "09:00";
        return DaysSuffix($"At {t}", part);
    }

    static string TimeRangeText(AutomationPart part)
    {
        string edge = part["edge"] == "left" ? "Left" : "Entered";
        string start = part["start"] ?? "22:00";
        string end = part["end"] ?? "07:00";
        return DaysSuffix($"{edge} {start} to {end}", part);
    }

    static string DaysSuffix(string head, AutomationPart part)
    {
        var days = part.List("days");
        if (days.Length == 0 || days.Length == 7) return head;
        var names = days.Select(d => int.TryParse(d, CultureInfo.InvariantCulture, out int n) && n is >= 0 and <= 6
            ? ((DayOfWeek)n).ToString()[..3]
            : d);
        return $"{head} ({string.Join(", ", names)})";
    }
}
